using QuaiMail.Core.Mail;
using QuaiMail.Core.Tests.Support;

namespace QuaiMail.Core.Tests.Mail;

/// <summary>Serveur qui n'annonce le rôle d'aucun dossier (pas de SPECIAL-USE).</summary>
public sealed partial class MailKitMailServiceTests
{
    [Fact]
    public async Task Answered_and_forwarded_are_noted_on_the_server_and_read_back()
    {
        var ct = TestContext.Current.CancellationToken;
        var account = Account();
        _credentials.SetPassword(account.Id, _imap.Password);

        await _service.MarkAnsweredAsync(account, "INBOX", 120, forwarded: false, ct);
        await _service.MarkAnsweredAsync(account, "INBOX", 119, forwarded: true, ct);

        var page = await _service.GetMessagesAsync(account, "INBOX", 0, 3, ReadFilter.All, ct);
        Assert.Equal([(true, false), (false, true), (false, false)], page.Messages.Select(m => (m.IsAnswered, m.IsForwarded)));
        var states = await _service.GetStatesAsync(account, "INBOX", [118, 119, 120], ct);
        Assert.Equal([(false, false), (false, true), (true, false)], states.States.OrderBy(s => s.Uid).Select(s => (s.IsAnswered, s.IsForwarded)));
        Assert.False(_imap.Folder("INBOX").Messages.Single(m => m.Uid == 119).Seen);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task MoveBack_finds_moved_mails_by_their_id_with_or_without_uidplus(bool modern)
    {
        var ct = TestContext.Current.CancellationToken;
        _imap.SupportsMove = _imap.SupportsUidPlus = modern;
        var account = Account();
        _credentials.SetPassword(account.Id, _imap.Password);
        static FakeMessage Mail(uint uid, string id) => new(uid, "Objet", "Léa", "lea@example.org", Newest)
        {
            Raw = System.Text.Encoding.UTF8.GetBytes($"From: lea@example.org\r\nSubject: Objet\r\nMessage-Id: <{id}>\r\n\r\nTexte\r\n"),
        };
        var (from, to) = (new FakeFolder("Tri"), new FakeFolder("Rangés"));
        from.Messages.AddRange([.. Enumerable.Range(1, 45).Select(i => Mail((uint)i, $"m{i}@example.org"))]);
        to.Messages.AddRange([Mail(1, "m2@example.org"), Mail(2, "autre@example.org")]);
        to.Name = "Ranges";
        _imap.Folders.AddRange([from, to]);

        await _service.MoveAsync(account, "Tri", [.. Enumerable.Range(1, 45).Select(i => (uint)i)], "Ranges", ct);
        Assert.Empty(from.Messages);

        // Plus d'une commande de recherche ; un ancien exemplaire du même mail, et les autres mails, restent où ils sont.
        var ids = Enumerable.Range(1, 45).Select(i => $"m{i}@example.org").Append("absent@example.org").ToList();
        Assert.Equal(45, await _service.MoveBackAsync(account, "Ranges", ids, "Tri", ct));
        Assert.Equal(45, from.Messages.Count);
        Assert.Equal([1u, 2], to.Messages.Select(m => m.Uid));
        Assert.Equal(0, await _service.MoveBackAsync(account, "Ranges", ["absent@example.org"], "Tri", ct));
    }

    [Fact]
    public async Task A_folder_is_renamed_with_its_children_and_only_deleted_once_empty()
    {
        var ct = TestContext.Current.CancellationToken;
        var account = Account();
        _credentials.SetPassword(account.Id, _imap.Password);
        var projects = new FakeFolder("Projets");
        FakeImapServer.Fill(projects, 3, Newest);
        _imap.Folders.Add(projects);
        _imap.Folders.Add(new FakeFolder("Projets/Maison"));

        Assert.Equal("Chantiers", await _service.RenameFolderAsync(account, "Projets", "Chantiers", ct));
        Assert.Equal("Chantiers/Jardin", await _service.RenameFolderAsync(account, "Chantiers/Maison", "Jardin", ct));
        Assert.Equal(["Chantiers", "Chantiers/Jardin"], _imap.Folders.Select(f => f.Name).Where(n => n.StartsWith("Chantiers", StringComparison.Ordinal)));
        Assert.Contains("SUBSCRIBE Chantiers", _imap.Commands);

        // Le séparateur du serveur n'est pas permis dans un nom : dit clairement, et la connexion sert encore.
        var refused = await Assert.ThrowsAsync<MailConnectionException>(() => _service.RenameFolderAsync(account, "Chantiers", "a/b", ct));
        Assert.Equal(MailError.InvalidFolderName, refused.Error);
        Assert.Equal(MailError.InvalidFolderName, (await Assert.ThrowsAsync<MailConnectionException>(() => _service.CreateFolderAsync(account, null, "a/b", ct))).Error);

        Assert.Equal([1u, 2, 3], await _service.GetUidsAsync(account, "Chantiers", ReadFilter.All, ct));
        Assert.Equal([1u, 2], await _service.GetUidsAsync(account, "Chantiers", ReadFilter.Unread, ct));
        Assert.True(await _service.DeleteFolderAsync(account, "Chantiers/Jardin", ct));
        Assert.False(await _service.DeleteFolderAsync(account, "Chantiers", ct));
        Assert.Equal(3, projects.Messages.Count);
        projects.Messages.Clear();
        Assert.True(await _service.DeleteFolderAsync(account, "Chantiers", ct));
        Assert.DoesNotContain(_imap.Folders, f => f.Name.StartsWith("Chantiers", StringComparison.Ordinal));
    }

    [Fact]
    public async Task Gmail_archives_to_all_mail_and_a_created_archive_folder_gets_its_role()
    {
        var ct = TestContext.Current.CancellationToken;
        var account = Account();
        _credentials.SetPassword(account.Id, _imap.Password);
        Assert.Equal("Archives perso", await _service.CreateFolderAsync(account, null, "Archives perso", ct));
        Assert.Equal("Archives/2027", await _service.CreateFolderAsync(account, "Archives", "2027", ct));
        Assert.Contains(await _service.GetFoldersAsync(account, ct), f => f is { FullName: "Archives/2027", Depth: 1, CanSelect: true });

        // Déjà créé (depuis un autre appareil) : c'est celui-là, sans doublon.
        Assert.Equal("Archives perso", await _service.CreateFolderAsync(account, null, "Archives perso", ct));
        Assert.Single(_imap.Folders, f => f.Name == "Archives perso");

        _imap.Folders.Add(new FakeFolder("[Gmail]", @"\Noselect"));
        _imap.Folders.Add(new FakeFolder("[Gmail]/Tous les messages", @"\All"));
        _imap.Folders.Add(new FakeFolder("virtuel", @"\All"));
        var folders = await _service.GetFoldersAsync(account, ct);
        Assert.Equal(FolderRole.Archive, folders.Single(f => f.FullName == "[Gmail]/Tous les messages").Role);
        Assert.Equal(FolderRole.None, folders.Single(f => f.FullName == "virtuel").Role);
    }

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
