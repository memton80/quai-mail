using QuaiMail.Core.Accounts;
using QuaiMail.Core.Compose;
using QuaiMail.Core.Drafts;
using QuaiMail.Core.Reading;
using QuaiMail.Core.Storage;
using QuaiMail.Core.Tests.Support;
using QuaiMail.Core.ViewModels;

namespace QuaiMail.Core.Tests.Compose;

public sealed class SignatureBlockTests
{
    [Theory]
    [InlineData("", null, "")]
    [InlineData("", "  ", "")]
    [InlineData("", "Alice\r06 01", "\n\n-- \nAlice\n06 01")]
    [InlineData("\n\n> cité", "Alice", "\n\n-- \nAlice\n\n> cité")]
    [InlineData("Texte du lien\n", "Alice", "Texte du lien\n\n-- \nAlice")]
    public void It_goes_below_the_text_and_above_the_quote(string body, string? signature, string expected) =>
        Assert.Equal(expected, SignatureBlock.Add(body, signature));

    [Theory]
    [InlineData("Salut\n\n-- \nAlice\n\n> cité", "Alice", "Bob", "Salut\n\n-- \nBob\n\n> cité")]
    [InlineData("Salut\n\n-- \nAlice\n\n> cité", "Alice", null, "Salut\n\n> cité")]
    [InlineData("Salut\n\n-- \nAlice M.", "Alice", "Bob", "Salut\n\n-- \nAlice M.")]    // Modifiée à la main : laissée.
    [InlineData("Salut", null, "Bob", "Salut")]
    [InlineData("\n\n> cité", null, "Bob", "\n\n-- \nBob\n\n> cité")]
    [InlineData("", null, "Bob", "\n\n-- \nBob")]
    public void It_follows_the_sending_account(string body, string? before, string? after, string expected) =>
        Assert.Equal(expected, SignatureBlock.Change(body, before, after));

    [Fact]
    public async Task Messages_carry_the_signature_of_their_account_and_a_lone_signature_is_an_empty_message()
    {
        using var temp = new TempDirectory();
        var paths = new AppPaths(temp.Path);
        var accounts = new AccountStore(paths);
        var alice = new Account
        {
            Address = "alice@example.org", UserName = "alice", Signature = "Alice\nAtelier du quai",
            Imap = new MailServer { Host = "imap.example.org", Port = 993 }, Smtp = new MailServer { Host = "smtp.example.org", Port = 465 },
        };
        accounts.Save(alice);
        accounts.Save(alice with { Id = Guid.NewGuid().ToString("N"), Address = "pro@example.org", Signature = "Alice, gérante" });
        Assert.Equal("Alice\nAtelier du quai", new AccountStore(paths).All[0].Signature);
        var drafts = new DraftStore(paths);
        var dialogs = new FakeDialogService();
        var mail = new FakeMailService();
        var shell = new ShellViewModel(dialogs, new KeyStrings(), drafts, new WindowStateStore(paths));
        var composer = new ComposerViewModel(accounts, drafts, mail, shell, dialogs, new FakeFileDialogs(), new KeyStrings());

        // Ouvert puis fermé sans rien écrire : aucune question, aucun brouillon.
        await composer.NewAsync(alice.Id);
        Assert.Equal("\n\n-- \nAlice\nAtelier du quai", composer.Body);
        await composer.CloseCommand.ExecuteAsync(null);
        Assert.Empty(dialogs.AskedDrafts);
        Assert.Empty(drafts.List());

        var original = MessageContent.FromMime(1, new MimeKit.MimeMessage([new MimeKit.MailboxAddress("Léa", "lea@example.org")], [], "Devis", new MimeKit.TextPart("plain") { Text = "Voici." }));
        await composer.ReplyAsync(original, alice, all: false);
        Assert.StartsWith("\n\n-- \nAlice\nAtelier du quai\n\nLe ", composer.Body, StringComparison.Ordinal);

        // Envoyé depuis l'autre compte : sa signature.
        composer.AccountIndex = 1;
        composer.Body = composer.Body.Replace('\n', '\r');
        await composer.SendCommand.ExecuteAsync(null);
        var sent = Assert.Single(mail.Sent);
        Assert.StartsWith("\n\n-- \nAlice, gérante\n\nLe ", sent.TextBody!.Replace("\r\n", "\n", StringComparison.Ordinal), StringComparison.Ordinal);
        Assert.Equal("pro@example.org", sent.From.Mailboxes.Single().Address);
    }
}
