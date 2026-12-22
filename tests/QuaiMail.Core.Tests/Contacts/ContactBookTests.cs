using MimeKit;
using QuaiMail.Core.Cache;
using QuaiMail.Core.Compose;
using QuaiMail.Core.Contacts;
using QuaiMail.Core.Mail;
using QuaiMail.Core.Tests.Support;
using QuaiMail.Core.ViewModels;

namespace QuaiMail.Core.Tests.Contacts;

public sealed class ContactBookTests : IDisposable
{
    private readonly TempDirectory _temp = new();

    public void Dispose()
    {
        Microsoft.Data.Sqlite.SqliteConnection.ClearAllPools();
        _temp.Dispose();
    }

    [Fact]
    public void Recipients_are_remembered_and_the_most_used_come_first()
    {
        var path = _temp.File("contacts.json");
        var book = new ContactBook(path);
        book.Remember([new MailboxAddress("Léa Dubois", "Lea@Example.org"), new MailboxAddress(null, "leon@example.org")]);
        book.Remember([new MailboxAddress("Léon", "leon@example.org"), new MailboxAddress("leon@example.org", "leon@example.org")]);

        Assert.Equal(["leon@example.org", "lea@example.org"], book.Find("le", 5).Select(c => c.Address));
        Assert.Equal(("Léon", 2), (book.Find("leon", 5)[0].Name, book.Find("leon", 5)[0].Uses));
        Assert.Equal(["lea@example.org"], book.Find("DUB", 5).Select(c => c.Address));
        Assert.Equal(["lea@example.org"], book.Find("lea dub", 5).Select(c => c.Address));
        Assert.Empty(book.Find("bois", 5));
        Assert.Empty(book.Find(" ", 5));

        // Un nom choisi à la main reste, même si le destinataire est écrit autrement ensuite. Relu depuis le disque.
        Assert.True(book.Add("Léa (atelier)", "lea@example.org"));
        book.Remember([new MailboxAddress("L. Dubois", "lea@example.org")]);
        Assert.Equal("Léa (atelier)", new ContactBook(path).Find("lea", 1)[0].Name);
        Assert.False(book.Add("x", "pas une adresse"));
        Assert.True(book.Remove("leon@example.org"));
        Assert.Single(new ContactBook(path).All);
    }

    [Fact]
    public void An_unreadable_book_is_set_aside()
    {
        var path = _temp.File("contacts.json");
        File.WriteAllText(path, "{ abîmé");
        Assert.Empty(new ContactBook(path).All);
        Assert.Single(Directory.GetFiles(_temp.Path, "contacts.json.corrompu-*"));
    }

    [Fact]
    public void Typing_completes_the_last_recipient_from_the_book_then_from_received_mails()
    {
        var book = new ContactBook(_temp.File("contacts.json"));
        book.Add("Martin, Hugo", "hugo@example.org");
        var cache = new MailCache(_temp.File("mail.db"));
        cache.SaveFolders("a", [new MailFolderInfo("INBOX", "INBOX", 0, FolderRole.Inbox, true, 0, 0), new MailFolderInfo("Spam", "Spam", 0, FolderRole.Junk, true, 0, 0)]);
        static MessageHeader From(uint uid, string name, string address) => new(uid, "Objet", name, address, DateTimeOffset.UnixEpoch.AddDays(uid), true, false, 1);
        cache.SaveMessages("a", "INBOX", 1, [From(1, "Hugo Bernard", "h.bernard@example.org"), From(2, "Hugo Martin", "HUGO@example.org"), From(3, "Hugues", "noreply@hugues.example")]);
        cache.SaveMessages("a", "Spam", 1, [From(4, "Hugo Gagnant", "gagnez@spam.example")]);
        var suggestions = new RecipientSuggestions(book, cache);

        var found = suggestions.For("\"Dubois, Léa\" <lea@example.org>; hug");
        Assert.Equal([("Martin, Hugo", "hugo@example.org"), ("Hugo Bernard", "h.bernard@example.org")], found.Select(f => (f.Name, f.Address)));
        Assert.Equal("\"Dubois, Léa\" <lea@example.org>, \"Martin, Hugo\" <hugo@example.org>, ", found[0].Result);
        Assert.Equal(["lea@example.org", "hugo@example.org"], Recipients.Parse(found[0].Result, out var invalid).Select(a => a.Address));
        Assert.Empty(invalid);

        // Déjà saisi, trop court, ou rien de tapé après la virgule : rien.
        Assert.DoesNotContain(suggestions.For("hugo@example.org, hugo"), s => s.Address == "hugo@example.org");
        Assert.Empty(suggestions.For("h"));
        Assert.Empty(suggestions.For("hugo@example.org, "));
        Assert.Empty(suggestions.For(null));
    }

    [Fact]
    public void The_settings_list_adds_renames_and_removes()
    {
        var book = new ContactBook(_temp.File("contacts.json"));
        var list = new ContactsViewModel(book, new KeyStrings());
        list.NewEntry = "Léa <lea@example.org>, bob@example.org";
        list.AddCommand.Execute(null);
        Assert.Equal([("bob@example.org", ""), ("Léa", "lea@example.org")], list.Items.Select(i => (i.Title, i.Details)));
        Assert.Equal(string.Empty, list.NewEntry);

        list.NewEntry = "Bob Martin <bob@example.org>";
        list.AddCommand.Execute(null);
        Assert.Equal(["Bob Martin", "Léa"], list.Items.Select(i => i.Title));
        list.NewEntry = "pas une adresse";
        list.AddCommand.Execute(null);
        Assert.Equal("Contacts_Invalid(pas une adresse)", list.ErrorMessage);
        list.Remove(list.Items[0]);
        Assert.Equal(["lea@example.org"], book.All.Select(c => c.Address));
    }
}
