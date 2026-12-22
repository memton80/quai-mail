using QuaiMail.Core.Mail;
using QuaiMail.Core.Tests.Support;

namespace QuaiMail.Core.Tests.Mail;

/// <summary>Serveur qui n'annonce le rôle d'aucun dossier (pas de SPECIAL-USE).</summary>
public sealed partial class MailKitMailServiceTests
{
    [Fact]
    public async Task Without_announced_roles_trash_and_sent_are_still_recognised()
    {
        _imap.Folders.RemoveAll(f => f.Name != "INBOX");
        foreach (var name in (string[])["Sent Items", "Deleted Items", "Drafts", "Junk E-mail", "Clients", "Clients/Corbeille"])
        {
            _imap.Folders.Add(new FakeFolder(name));
        }

        _smtp.AcceptMail = true;
        var account = Stored();
        var ct = TestContext.Current.CancellationToken;

        var folders = await _service.GetFoldersAsync(account, ct);
        Assert.Equal(
            [("INBOX", FolderRole.Inbox), ("Drafts", FolderRole.Drafts), ("Sent Items", FolderRole.Sent), ("Junk E-mail", FolderRole.Junk), ("Deleted Items", FolderRole.Trash), ("Clients", FolderRole.None), ("Clients/Corbeille", FolderRole.None)],
            folders.Select(f => (f.FullName, f.Role)));

        // Les opérations visent les mêmes dossiers que ceux affichés.
        Assert.True(await _service.MoveToTrashAsync(account, "INBOX", 120, ct));
        Assert.Single(_imap.Folder("Deleted Items").Messages);
        Assert.False(await _service.MoveToTrashAsync(account, "Deleted Items", 1, ct));
        var message = new MimeKit.MimeMessage([new MimeKit.MailboxAddress("Alice", "alice@example.org")], [new MimeKit.MailboxAddress("Léa", "lea@example.org")], "Bonjour", new MimeKit.TextPart("plain") { Text = "Coucou" });
        Assert.Equal("Sent Items", (await _service.SendAsync(account, message, ct)).SentCopy);
        Assert.Equal("Drafts", (await _service.SaveDraftAsync(account, message, null, ct))?.Folder);
    }
}
