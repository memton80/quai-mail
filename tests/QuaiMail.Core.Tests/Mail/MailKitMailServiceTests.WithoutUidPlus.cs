using System.Text;
using QuaiMail.Core.Mail;
using QuaiMail.Core.Tests.Support;

namespace QuaiMail.Core.Tests.Mail;

/// <summary>Serveurs sans l'extension UIDPLUS : ni UID donné après un ajout, ni effacement par UID.</summary>
public sealed partial class MailKitMailServiceTests
{
    [Fact]
    public async Task Without_uidplus_drafts_do_not_pile_up()
    {
        _imap.SupportsUidPlus = false;
        var account = Stored();
        var ct = TestContext.Current.CancellationToken;
        var drafts = _imap.Folder("Brouillons");
        drafts.Messages.Add(new FakeMessage(1, "Autre brouillon", "Alice", "alice@example.org", Newest));
        MimeKit.MimeMessage Draft(string body) => new([new MimeKit.MailboxAddress("Alice", "alice@example.org")], [], "Brouillon", new MimeKit.TextPart("plain") { Text = body });

        ServerCopy? copy = null;
        foreach (var body in (string[])["v1", "v2", "v3"])
        {
            copy = await _service.SaveDraftAsync(account, Draft(body), copy, ct);
        }

        Assert.Equal(["Autre brouillon", "Brouillon"], drafts.Messages.Select(m => m.Subject));
        Assert.Contains("v3", Encoding.UTF8.GetString(drafts.Messages[1].Raw!), StringComparison.Ordinal);
        Assert.Equal(drafts.Messages[1].Uid, copy?.Uid);

        await _service.DeleteDraftAsync(account, copy!, ct);
        Assert.Equal(["Autre brouillon"], drafts.Messages.Select(m => m.Subject));
    }

    [Fact]
    public async Task Without_uidplus_a_mail_deleted_for_good_is_erased_and_leaves_the_list()
    {
        _imap.SupportsUidPlus = false;
        var account = Stored();
        var ct = TestContext.Current.CancellationToken;

        await _service.DeletePermanentlyAsync(account, "INBOX", [119u, 118], ct);

        Assert.DoesNotContain(_imap.Folder("INBOX").Messages, m => m.Uid is 118 or 119);
        Assert.Equal(118, _imap.Folder("INBOX").Messages.Count);
    }

    [Fact]
    public async Task Without_uidplus_nothing_is_erased_while_another_program_has_marked_mails_deleted()
    {
        // Le 50 est marqué supprimé par un autre logiciel : un EXPUNGE général l'effacerait avec les nôtres.
        _imap.SupportsUidPlus = false;
        var account = Stored();
        var ct = TestContext.Current.CancellationToken;
        var inbox = _imap.Folder("INBOX");
        inbox.Messages[49] = inbox.Messages[49] with { Deleted = true };

        await _service.DeletePermanentlyAsync(account, "INBOX", [119u, 118], ct);

        Assert.DoesNotContain("EXPUNGE", _imap.Commands);
        Assert.True(inbox.Messages.Single(m => m.Uid == 50).Deleted);

        // Les nôtres restent sur le serveur, marqués, mais Quai Mail ne les montre plus nulle part.
        var page = await _service.GetMessagesAsync(account, "INBOX", 0, 50, ReadFilter.All, ct);
        Assert.Equal([120u, 117u, 116u], page.Messages.Take(3).Select(m => m.Uid));
        Assert.Equal((50, 117), (page.Messages.Count, page.Total));
        Assert.DoesNotContain((await _service.GetMessagesAsync(account, "INBOX", 50, 100, ReadFilter.All, ct)).Messages, m => m.Uid == 50);
        Assert.DoesNotContain((await _service.GetMessagesAsync(account, "INBOX", 0, 10, ReadFilter.Unread, ct)).Messages, m => m.Uid is 118 or 119);
        Assert.Equal([120u], (await _service.GetStatesAsync(account, "INBOX", [118, 119, 120], ct)).States.Select(s => s.Uid));
        Assert.Empty(await _service.SearchAsync(account, "INBOX", new MailSearch { Text = "Message 119" }, 5, ct));

        // L'autre logiciel a fini : la prochaine suppression efface aussi les nôtres restés marqués.
        inbox.Messages.RemoveAll(m => m.Uid == 50);
        await _service.DeletePermanentlyAsync(account, "INBOX", [117u], ct);
        Assert.DoesNotContain(inbox.Messages, m => m.Uid is 117 or 118 or 119);
        Assert.Equal(116, inbox.Messages.Count);
    }

    [Fact]
    public async Task Without_move_nor_uidplus_a_move_leaves_the_mails_of_others_alone()
    {
        _imap.SupportsUidPlus = false;
        _imap.SupportsMove = false;
        var account = Stored();
        var ct = TestContext.Current.CancellationToken;
        var inbox = _imap.Folder("INBOX");
        inbox.Messages[49] = inbox.Messages[49] with { Deleted = true };

        Assert.True(await _service.MoveToTrashAsync(account, "INBOX", [120u], ct));

        Assert.Equal("Message 120", Assert.Single(_imap.Folder("Corbeille").Messages).Subject);
        Assert.DoesNotContain((await _service.GetMessagesAsync(account, "INBOX", 0, 5, ReadFilter.All, ct)).Messages, m => m.Uid == 120);
        Assert.True(inbox.Messages.Single(m => m.Uid == 50).Deleted);
        Assert.DoesNotContain("EXPUNGE", _imap.Commands);
        Assert.DoesNotContain(_imap.Commands, c => c.StartsWith("UID STORE 50", StringComparison.OrdinalIgnoreCase));
    }
}
