using QuaiMail.Core.Accounts;
using QuaiMail.Core.Mail;
using QuaiMail.Core.Tests.Support;

namespace QuaiMail.Core.Tests.Mail;

/// <summary>Le vrai service (MailKit) contre des faux serveurs IMAP / SMTP locaux en TLS : jamais de vrai compte.</summary>
public sealed partial class MailKitMailServiceTests : IAsyncLifetime
{
    private static readonly DateTimeOffset Newest = new(2026, 11, 25, 9, 30, 0, TimeSpan.FromHours(1));

    private readonly FakeImapServer _imap = new();
    private readonly FakeSmtpServer _smtp = new();
    private readonly MemoryCredentialStore _credentials = new();
    private MailKitMailService _service = null!;

    public ValueTask InitializeAsync()
    {
        _imap.Folders.Add(new FakeFolder("INBOX"));
        _imap.Folders.Add(new FakeFolder("Brouillons", @"\Drafts"));
        _imap.Folders.Add(new FakeFolder("Envoyés", @"\Sent"));
        _imap.Folders.Add(new FakeFolder("Corbeille", @"\Trash"));
        _imap.Folders.Add(new FakeFolder("Archives", @"\Noselect"));
        _imap.Folders.Add(new FakeFolder("Archives/2026"));
        FakeImapServer.Fill(_imap.Folder("INBOX"), 120, Newest);
        _imap.Folder("Archives/2026").Messages.Add(new FakeMessage(7, "Facture d'électricité", "EDF", "facture@example.org", Newest.AddDays(-30), Seen: true, Flagged: true));
        _service = new MailKitMailService(_credentials, null, TestCertificate.Pinned) { Timeout = TimeSpan.FromSeconds(10) };
        return ValueTask.CompletedTask;
    }

    public async ValueTask DisposeAsync()
    {
        await _service.DisposeAsync();
        await _imap.DisposeAsync();
        await _smtp.DisposeAsync();
    }

    [Fact]
    public async Task Verify_logs_in_to_imap_and_smtp_without_sending_anything()
    {
        await _service.VerifyAsync(Account(), _imap.Password, TestContext.Current.CancellationToken);

        Assert.Contains("AUTHENTICATE", _imap.Commands);
        Assert.Contains("AUTH", _smtp.Commands);
        Assert.Equal(0, _smtp.SendAttempts);
        Assert.DoesNotContain(_smtp.Commands, c => c.StartsWith("MAIL", StringComparison.OrdinalIgnoreCase) || c.StartsWith("DATA", StringComparison.OrdinalIgnoreCase));
    }

    [Fact]
    public async Task A_cut_during_the_transfer_may_have_sent_the_mail_a_server_that_does_not_answer_has_not()
    {
        var account = Account();
        _credentials.SetPassword(account.Id, _imap.Password);
        _smtp.AcceptMail = true;
        _smtp.CutAfterData = true;
        MimeKit.MimeMessage Message() => new([new MimeKit.MailboxAddress("Alice", "alice@example.org")], [new MimeKit.MailboxAddress("Léa", "lea@example.org")], "Objet", new MimeKit.TextPart("plain") { Text = "Texte" });

        var cut = await Assert.ThrowsAsync<MailConnectionException>(() => _service.SendAsync(account, Message(), TestContext.Current.CancellationToken));
        Assert.True(cut.MayHaveBeenSent);
        Assert.False(cut.IsUnreachable);
        Assert.Single(_smtp.Received);

        // Serveur arrêté : plus personne sur ce port.
        var stopped = new FakeSmtpServer();
        var gone = account with { Smtp = stopped.Endpoint };
        await stopped.DisposeAsync();
        var unreachable = await Assert.ThrowsAsync<MailConnectionException>(() => _service.SendAsync(gone, Message(), TestContext.Current.CancellationToken));
        Assert.True(unreachable.IsUnreachable);
        Assert.False(unreachable.MayHaveBeenSent);
    }

    [Fact]
    public async Task Verify_works_with_starttls_too()
    {
        await using var imap = new FakeImapServer(MailSecurity.StartTls);
        await using var smtp = new FakeSmtpServer(MailSecurity.StartTls);
        imap.Folders.Add(new FakeFolder("INBOX"));
        var account = Account() with { Imap = imap.Endpoint, Smtp = smtp.Endpoint };

        await _service.VerifyAsync(account, imap.Password, TestContext.Current.CancellationToken);

        Assert.Contains("STARTTLS", imap.Commands);
        Assert.Contains("STARTTLS", smtp.Commands);
    }

    [Fact]
    public async Task A_wrong_password_is_an_authentication_error_that_never_contains_the_password()
    {
        var error = await Assert.ThrowsAsync<MailConnectionException>(
            () => _service.VerifyAsync(Account(), "mauvais secret", TestContext.Current.CancellationToken));

        Assert.Equal(MailError.Authentication, error.Error);
        Assert.Equal("IMAP", error.Protocol);
        Assert.Equal($"localhost:{_imap.Port}", error.Server);
        Assert.DoesNotContain("mauvais secret", error.ToString(), StringComparison.Ordinal);
    }

    [Fact]
    public async Task A_certificate_that_windows_does_not_trust_is_refused()
    {
        // Validation normale (celle de l'application) : le certificat auto-signé du faux serveur est refusé.
        await using var strict = new MailKitMailService(_credentials) { Timeout = TimeSpan.FromSeconds(10) };

        var error = await Assert.ThrowsAsync<MailConnectionException>(
            () => strict.VerifyAsync(Account(), _imap.Password, TestContext.Current.CancellationToken));

        Assert.Equal(MailError.Certificate, error.Error);
        Assert.DoesNotContain("AUTHENTICATE", _imap.Commands);
    }

    [Fact]
    public async Task An_unknown_host_is_reported_as_such()
    {
        var account = Account() with { Imap = new MailServer { Host = "serveur-inexistant.invalid", Port = 993 } };

        var error = await Assert.ThrowsAsync<MailConnectionException>(
            () => _service.VerifyAsync(account, "x", TestContext.Current.CancellationToken));

        Assert.Equal(MailError.HostNotFound, error.Error);
    }

    [Fact]
    public async Task A_closed_port_is_a_connection_failure()
    {
        var account = Account() with { Imap = new MailServer { Host = "localhost", Port = ClosedPort() } };

        var error = await Assert.ThrowsAsync<MailConnectionException>(
            () => _service.VerifyAsync(account, "x", TestContext.Current.CancellationToken));

        Assert.Equal(MailError.ConnectionFailed, error.Error);
    }

    [Fact]
    public async Task Folders_come_with_their_role_depth_and_counts()
    {
        var account = Stored();

        var folders = await _service.GetFoldersAsync(account, TestContext.Current.CancellationToken);

        Assert.Equal(["INBOX", "Brouillons", "Envoyés", "Corbeille", "Archives", "Archives/2026"], folders.Select(f => f.FullName));
        var inbox = folders[0];
        Assert.Equal(FolderRole.Inbox, inbox.Role);
        Assert.Equal(120, inbox.Total);
        Assert.Equal(80, inbox.Unread);
        Assert.Equal(FolderRole.Drafts, folders[1].Role);
        Assert.Equal(FolderRole.Sent, folders[2].Role);
        Assert.Equal(FolderRole.Trash, folders[3].Role);
        Assert.False(folders[4].CanSelect);
        Assert.Equal(1, folders[5].Depth);
        Assert.Equal("2026", folders[5].Name);
    }

    [Fact]
    public async Task Headers_come_by_pages_newest_first()
    {
        var account = Stored();

        var first = await _service.GetMessagesAsync(account, "INBOX", 0, 50, ReadFilter.All, TestContext.Current.CancellationToken);
        var second = await _service.GetMessagesAsync(account, "INBOX", 50, 50, ReadFilter.All, TestContext.Current.CancellationToken);
        var last = await _service.GetMessagesAsync(account, "INBOX", 100, 50, ReadFilter.All, TestContext.Current.CancellationToken);
        var beyond = await _service.GetMessagesAsync(account, "INBOX", 120, 50, ReadFilter.All, TestContext.Current.CancellationToken);

        Assert.Equal(120, first.Total);
        Assert.Equal(1u, first.UidValidity);
        Assert.Equal(Enumerable.Range(71, 50).Reverse().Select(i => (uint)i), first.Messages.Select(m => m.Uid));
        Assert.Equal(Enumerable.Range(21, 50).Reverse().Select(i => (uint)i), second.Messages.Select(m => m.Uid));
        Assert.Equal(Enumerable.Range(1, 20).Reverse().Select(i => (uint)i), last.Messages.Select(m => m.Uid));
        Assert.Empty(beyond.Messages);

        var newest = first.Messages[0];
        Assert.Equal("Message 120", newest.Subject);
        Assert.Equal("Expéditeur 120", newest.FromName);
        Assert.Equal("expediteur120@example.org", newest.FromAddress);
        Assert.Equal(Newest, newest.Date);
        Assert.True(newest.IsRead);
        Assert.False(first.Messages[1].IsRead);

        // Une seule connexion pour tout : elle est gardée ouverte par compte.
        Assert.Equal(1, _imap.ConnectionCount);
        Assert.DoesNotContain(_imap.Commands, c => c.StartsWith("SELECT", StringComparison.OrdinalIgnoreCase) || c.StartsWith("STORE", StringComparison.OrdinalIgnoreCase));
    }

    [Fact]
    public async Task Unread_or_read_only_headers_are_searched_on_the_server_and_come_by_pages()
    {
        var account = Stored();
        var ct = TestContext.Current.CancellationToken;

        // Boîte de réception du faux serveur : 120 mails, lus quand l'UID est un multiple de 3.
        var unread = await _service.GetMessagesAsync(account, "INBOX", 0, 50, ReadFilter.Unread, ct);
        var unreadEnd = await _service.GetMessagesAsync(account, "INBOX", 50, 50, ReadFilter.Unread, ct);
        var read = await _service.GetMessagesAsync(account, "INBOX", 0, 50, ReadFilter.Read, ct);
        var beyond = await _service.GetMessagesAsync(account, "INBOX", 40, 50, ReadFilter.Read, ct);

        var allUnread = Enumerable.Range(1, 120).Where(i => i % 3 != 0).Reverse().Select(i => (uint)i).ToList();
        Assert.Equal(80, unread.Total);
        Assert.Equal(allUnread.Take(50), unread.Messages.Select(m => m.Uid));
        Assert.Equal(allUnread.Skip(50), unreadEnd.Messages.Select(m => m.Uid));
        Assert.All(unread.Messages, m => Assert.False(m.IsRead));
        Assert.Equal(40, read.Total);
        Assert.Equal(Enumerable.Range(1, 40).Select(i => (uint)(i * 3)).Reverse(), read.Messages.Select(m => m.Uid));
        Assert.All(read.Messages, m => Assert.True(m.IsRead));
        Assert.Empty(beyond.Messages);
        Assert.Equal(40, beyond.Total);

        // Rien n'est modifié : le dossier est ouvert en lecture seule.
        Assert.DoesNotContain(_imap.Commands, c => c.StartsWith("SELECT", StringComparison.OrdinalIgnoreCase) || c.StartsWith("STORE", StringComparison.OrdinalIgnoreCase));
    }

    [Fact]
    public async Task States_tell_which_mails_are_still_on_the_server()
    {
        var account = Stored();
        _imap.Folder("INBOX").Messages.RemoveAll(m => m.Uid == 118);

        var states = await _service.GetStatesAsync(account, "INBOX", [117, 118, 120], TestContext.Current.CancellationToken);

        Assert.Equal(1u, states.UidValidity);
        Assert.Equal([new MessageState(117, true, false), new MessageState(120, true, false)], states.States.OrderBy(s => s.Uid));
        Assert.Empty((await _service.GetStatesAsync(account, "INBOX", [], TestContext.Current.CancellationToken)).States);
        Assert.Equal(121u, (await _service.GetMessagesAsync(account, "INBOX", 0, 5, ReadFilter.All, TestContext.Current.CancellationToken)).UidNext);
        Assert.DoesNotContain(_imap.Commands, c => c.StartsWith("SELECT", StringComparison.OrdinalIgnoreCase));
    }

    [Fact]
    public async Task A_sub_folder_is_read_with_flags_and_non_ascii_subjects()
    {
        var account = Stored();

        var page = await _service.GetMessagesAsync(account, "Archives/2026", 0, 50, ReadFilter.All, TestContext.Current.CancellationToken);

        var message = Assert.Single(page.Messages);
        Assert.Equal("Facture d'électricité", message.Subject);
        Assert.Equal("EDF", message.Sender);
        Assert.True(message.IsFlagged);
    }

    [Fact]
    public async Task A_whole_message_is_read_without_marking_it_then_flags_change_on_request()
    {
        var builder = new MimeKit.BodyBuilder { HtmlBody = "<p>Bonjour <img src=\"cid:logo@example.org\"></p>", TextBody = "Bonjour" };
        var logo = builder.LinkedResources.Add("logo.png", new byte[] { 0x89, 0x50, 0x4E, 0x47 });
        logo.ContentId = "logo@example.org";
        builder.Attachments.Add("devis.pdf", "%PDF-1.7"u8.ToArray());
        var mime = new MimeKit.MimeMessage([new MimeKit.MailboxAddress("Léa", "lea@example.org")], [new MimeKit.MailboxAddress("Alice", "alice@example.org")], "Devis cuisine", builder.ToMessageBody());
        using var raw = new MemoryStream();
        mime.WriteTo(raw);
        var inbox = _imap.Folder("INBOX");
        inbox.Messages[^1] = inbox.Messages[^1] with { Raw = raw.ToArray(), Seen = false };
        var account = Stored();

        var content = await _service.GetMessageAsync(account, "INBOX", 120, TestContext.Current.CancellationToken);

        Assert.Equal("Devis cuisine", content.Subject);
        Assert.Equal("Léa <lea@example.org>", content.From);
        Assert.Equal("Alice <alice@example.org>", content.To);
        Assert.Contains("logo@example.org", content.ContentIds);
        Assert.Equal("devis.pdf", Assert.Single(content.Attachments).FileName);
        Assert.Contains($"{QuaiMail.Core.Reading.HtmlCleaner.MessageOrigin}/cid/logo%40example.org", content.BodyHtml(false).Html, StringComparison.Ordinal);
        Assert.Equal((ContentType: "image/png", Length: 4), (await content.GetImageAsync("logo@example.org", TestContext.Current.CancellationToken)) is { } image ? (image.ContentType, image.Data.Length) : default);
        Assert.False(inbox.Messages[^1].Seen);
        Assert.Contains(_imap.Commands, c => c.Contains("BODY.PEEK[]", StringComparison.OrdinalIgnoreCase));

        await _service.SetFlagsAsync(account, "INBOX", 120, seen: true, flagged: true, TestContext.Current.CancellationToken);
        Assert.True(inbox.Messages[^1].Seen);
        Assert.True(inbox.Messages[^1].Flagged);

        await _service.SetFlagsAsync(account, "INBOX", 120, seen: false, flagged: null, TestContext.Current.CancellationToken);
        Assert.False(inbox.Messages[^1].Seen);
        Assert.True(inbox.Messages[^1].Flagged);

        // Jamais d'effacement au passage (ni EXPUNGE ni CLOSE sur un dossier ouvert en écriture).
        Assert.DoesNotContain(_imap.Commands, c => c.StartsWith("EXPUNGE", StringComparison.OrdinalIgnoreCase) || c.StartsWith("CLOSE", StringComparison.OrdinalIgnoreCase));
    }

    [Fact]
    public async Task Sending_goes_through_smtp_then_a_copy_is_filed_in_sent()
    {
        _smtp.AcceptMail = true;
        var account = Stored();
        var message = new MimeKit.MimeMessage([new MimeKit.MailboxAddress("Alice", "alice@example.org")], [new MimeKit.MailboxAddress("Léa", "lea@example.org")], "Bonjour", new MimeKit.TextPart("plain") { Text = "Coucou" });
        message.Bcc.Add(new MimeKit.MailboxAddress("Cachée", "cache@example.org"));

        var outcome = await _service.SendAsync(account, message, TestContext.Current.CancellationToken);

        var received = Assert.Single(_smtp.Received);
        Assert.Equal("alice@example.org", received.From);
        Assert.Equal(["lea@example.org", "cache@example.org"], received.To);
        Assert.DoesNotContain("cache@example.org", System.Text.Encoding.UTF8.GetString(received.Data), StringComparison.Ordinal);
        Assert.Equal("Envoyés", outcome.SentCopy);
        var copy = Assert.Single(_imap.Folder("Envoyés").Messages);
        Assert.Equal("Bonjour", copy.Subject);
        Assert.True(copy.Seen);
    }

    [Fact]
    public async Task A_refused_send_says_why_and_files_nothing()
    {
        // Le faux serveur refuse tout envoi par défaut.
        var account = Stored();
        var message = new MimeKit.MimeMessage([new MimeKit.MailboxAddress("Alice", "alice@example.org")], [new MimeKit.MailboxAddress("Léa", "lea@example.org")], "Bonjour", new MimeKit.TextPart("plain") { Text = "Coucou" });

        var error = await Assert.ThrowsAsync<MailConnectionException>(() => _service.SendAsync(account, message, TestContext.Current.CancellationToken));

        Assert.Equal("SMTP", error.Protocol);
        Assert.Empty(_imap.Folder("Envoyés").Messages);
    }

    [Fact]
    public async Task A_draft_copy_replaces_the_previous_one_and_nothing_else()
    {
        var account = Stored();
        var drafts = _imap.Folder("Brouillons");
        // Un mail marqué supprimé par un autre logiciel : il ne doit jamais être effacé par Quai Mail.
        drafts.Messages.Add(new FakeMessage(1, "Autre brouillon", "Alice", "alice@example.org", Newest) { Deleted = true });
        MimeKit.MimeMessage Draft(string body) => new([new MimeKit.MailboxAddress("Alice", "alice@example.org")], [], "Brouillon", new MimeKit.TextPart("plain") { Text = body });

        var first = await _service.SaveDraftAsync(account, Draft("v1"), null, TestContext.Current.CancellationToken);
        var second = await _service.SaveDraftAsync(account, Draft("v2"), first, TestContext.Current.CancellationToken);

        Assert.Equal(new ServerCopy("Brouillons", 2), first);
        Assert.Equal(new ServerCopy("Brouillons", 3), second);
        Assert.Equal([1u, 3u], drafts.Messages.Select(m => m.Uid));
        Assert.True(drafts.Messages[1].Draft);

        await _service.DeleteDraftAsync(account, second!, TestContext.Current.CancellationToken);
        Assert.Equal([1u], drafts.Messages.Select(m => m.Uid));
        Assert.DoesNotContain(_imap.Commands, c => c.Equals("EXPUNGE", StringComparison.OrdinalIgnoreCase) || c.StartsWith("CLOSE", StringComparison.OrdinalIgnoreCase));
    }

    [Fact]
    public async Task Deleting_moves_to_the_trash_and_only_then_deletes_for_good()
    {
        var account = Stored();
        var inbox = _imap.Folder("INBOX");
        var trash = _imap.Folder("Corbeille");

        Assert.True(await _service.MoveToTrashAsync(account, "INBOX", 120, TestContext.Current.CancellationToken));
        Assert.DoesNotContain(inbox.Messages, m => m.Uid == 120);
        var trashed = Assert.Single(trash.Messages);
        Assert.Equal("Message 120", trashed.Subject);

        // Déjà dans la corbeille : pas de corbeille de la corbeille, la suppression définitive est à confirmer.
        Assert.False(await _service.MoveToTrashAsync(account, "Corbeille", trashed.Uid, TestContext.Current.CancellationToken));
        await _service.DeletePermanentlyAsync(account, "Corbeille", trashed.Uid, TestContext.Current.CancellationToken);
        Assert.Empty(trash.Messages);
        Assert.Equal(119, inbox.Messages.Count);
        Assert.DoesNotContain(_imap.Commands, c => c.Equals("EXPUNGE", StringComparison.OrdinalIgnoreCase));
    }

    [Fact]
    public async Task A_selection_is_marked_moved_and_deleted_with_one_command_each()
    {
        var account = Stored();
        var inbox = _imap.Folder("INBOX");
        var trash = _imap.Folder("Corbeille");
        var ct = TestContext.Current.CancellationToken;
        int Count(string start) => _imap.Commands.Count(c => c.StartsWith(start, StringComparison.OrdinalIgnoreCase));

        // Ordre et doublons sans importance : le jeu envoyé est compact.
        await _service.SetFlagsAsync(account, "INBOX", [110u, 101, 103, 102, 101], seen: true, flagged: null, ct);
        Assert.All(inbox.Messages.Where(m => m.Uid is (>= 101 and <= 103) or 110), m => Assert.True(m.Seen));
        Assert.False(inbox.Messages.Single(m => m.Uid == 104).Seen);
        Assert.Equal(1, Count("UID STORE"));
        Assert.Contains(_imap.Commands, c => c.StartsWith("UID STORE 101:103,110 ", StringComparison.OrdinalIgnoreCase));

        Assert.True(await _service.MoveToTrashAsync(account, "INBOX", [101u, 102, 103], ct));
        Assert.Equal(["Message 101", "Message 102", "Message 103"], trash.Messages.Select(m => m.Subject).Order());
        await _service.MoveAsync(account, "INBOX", [104u, 105], "Archives/2026", ct);
        Assert.Equal(3, _imap.Folder("Archives/2026").Messages.Count);
        Assert.Equal(2, Count("UID MOVE"));
        Assert.Equal(115, inbox.Messages.Count);

        // Dans la corbeille : rien ne bouge, la suppression définitive (confirmée par l'appelant) ne vise que ces UID.
        var trashed = trash.Messages.Select(m => m.Uid).ToList();
        Assert.False(await _service.MoveToTrashAsync(account, "Corbeille", trashed, ct));
        await _service.DeletePermanentlyAsync(account, "Corbeille", trashed, ct);
        Assert.Empty(trash.Messages);
        Assert.Equal(1, Count("UID EXPUNGE"));
        Assert.DoesNotContain(_imap.Commands, c => c.Equals("EXPUNGE", StringComparison.OrdinalIgnoreCase));
    }

    [Fact]
    public async Task A_message_moves_to_another_folder_and_the_server_search_finds_mails()
    {
        var account = Stored();

        await _service.MoveAsync(account, "INBOX", 119, "Archives/2026", TestContext.Current.CancellationToken);
        Assert.Contains(_imap.Folder("Archives/2026").Messages, m => m.Subject == "Message 119");

        var found = await _service.SearchAsync(account, "INBOX", new MailSearch { Text = "Message 11" }, 5, TestContext.Current.CancellationToken);
        Assert.Equal([118u, 117u, 116u, 115u, 114u], found.Select(h => h.Uid));
    }

    [Fact]
    public void Gmail_and_outlook_keep_their_own_sent_copy()
    {
        Assert.True(MailKitMailService.ServerKeepsSentCopy(Account() with { Smtp = new MailServer { Host = "smtp.gmail.com", Port = 465 } }));
        Assert.True(MailKitMailService.ServerKeepsSentCopy(Account() with { Smtp = new MailServer { Host = "smtp-mail.outlook.com", Port = 587 } }));
        Assert.False(MailKitMailService.ServerKeepsSentCopy(Account()));
    }

    [Fact]
    public async Task Without_a_stored_password_nothing_is_attempted()
    {
        var account = Account();

        var error = await Assert.ThrowsAsync<MailConnectionException>(
            () => _service.GetFoldersAsync(account, TestContext.Current.CancellationToken));

        Assert.Equal(MailError.MissingPassword, error.Error);
        Assert.Equal(0, _imap.ConnectionCount);
    }

    [Fact]
    public async Task After_disconnecting_the_next_call_reconnects()
    {
        var account = Stored();
        await _service.GetFoldersAsync(account, TestContext.Current.CancellationToken);

        await _service.DisconnectAsync(account.Id);
        await _service.GetFoldersAsync(account, TestContext.Current.CancellationToken);

        Assert.Equal(2, _imap.ConnectionCount);
    }

    private Account Account() => new()
    {
        Address = "alice@example.org",
        UserName = _imap.UserName,
        Imap = _imap.Endpoint,
        Smtp = _smtp.Endpoint,
    };

    private Account Stored()
    {
        var account = Account();
        _credentials.SetPassword(account.Id, _imap.Password);
        return account;
    }

    private static int ClosedPort()
    {
        var listener = new System.Net.Sockets.TcpListener(System.Net.IPAddress.Loopback, 0);
        listener.Start();
        var port = ((System.Net.IPEndPoint)listener.LocalEndpoint).Port;
        listener.Stop();
        return port;
    }
}
