using QuaiMail.Core.Accounts;
using QuaiMail.Core.Mail;
using QuaiMail.Core.Safety;

namespace QuaiMail.Core.Tests.ViewModels;

/// <summary>Mails qui portent l'adresse du compte lui-même : n'importe qui peut l'écrire dans « De ».</summary>
public sealed partial class MailViewModelsTests
{
    private const string Pixel = "<p>Votre compte a été piraté</p><img src=\"https://tracker.example/pixel.gif\">";

    [Fact]
    public async Task A_mail_from_ones_own_address_that_nothing_confirms_is_not_trusted()
    {
        // Faux mail « de soi-même », et un serveur qui ne note aucun résultat d'authentification.
        var reader = await ReadFromMyselfAsync(_ => { });

        Assert.Equal(SenderStatus.Suspicious, reader.Sender);
        Assert.Equal(1, reader.BlockedImages);
        Assert.DoesNotContain("tracker.example", reader.Page, StringComparison.Ordinal);
        Assert.StartsWith("Safety_OwnUnverified(alice@example.org)", reader.SafetyMessage, StringComparison.Ordinal);
        Assert.False(reader.CanTrustSender);
    }

    [Theory]
    [InlineData("mx.example.org; dkim=none; spf=neutral smtp.mailfrom=evil.example")]
    [InlineData("mx.example.org; dkim=pass header.d=evil.example")]
    public async Task Results_that_do_not_confirm_ones_own_address_are_not_a_success(string results)
    {
        var reader = await ReadFromMyselfAsync(m => m.Headers.Insert(0, "Authentication-Results", results));

        Assert.Equal(SenderStatus.Suspicious, reader.Sender);
        Assert.Equal(1, reader.BlockedImages);
    }

    [Fact]
    public async Task A_success_written_by_the_sender_itself_proves_nothing()
    {
        // Le serveur de réception ajoute « Received » en tête ; ce que l'expéditeur a écrit reste en dessous.
        var reader = await ReadFromMyselfAsync(m =>
        {
            m.Headers.Insert(0, "Authentication-Results", "mx.example.org; dmarc=pass header.from=example.org");
            m.Headers.Insert(0, "Received", "from evil.example (evil.example [192.0.2.1]) by mx.example.org; Wed, 25 Nov 2026 10:00:00 +0000");
        });

        Assert.Equal(SenderStatus.Suspicious, reader.Sender);
    }

    [Theory]
    [InlineData("mx.example.org; dmarc=pass header.from=example.org")]
    [InlineData("mx.example.org; dkim=pass header.d=example.org")]
    [InlineData("mx.example.org; spf=pass smtp.mailfrom=alice@example.org")]
    public async Task A_mail_from_ones_own_address_confirmed_by_the_server_is_trusted(string results)
    {
        var reader = await ReadFromMyselfAsync(m =>
        {
            m.Headers.Insert(0, "Received", "from smtp.example.org by mx.example.org; Wed, 25 Nov 2026 10:00:00 +0000");
            m.Headers.Insert(0, "Authentication-Results", results);
        });

        Assert.Equal(SenderStatus.Trusted, reader.Sender);
        Assert.Equal(0, reader.BlockedImages);
    }

    [Fact]
    public async Task Gmail_notes_its_results_below_its_own_received_header()
    {
        var reader = await ReadFromMyselfAsync(m =>
        {
            m.Headers.Insert(0, "Authentication-Results", "mx.google.com; dmarc=pass header.from=example.org");
            m.Headers.Insert(0, "Received", "from smtp.example.org by mx.google.com; Wed, 25 Nov 2026 10:00:00 +0000");
        }, imapHost: "imap.gmail.com");

        Assert.Equal(SenderStatus.Trusted, reader.Sender);
    }

    [Fact]
    public async Task What_one_sent_oneself_is_trusted_in_the_sent_folder()
    {
        var reader = await ReadFromMyselfAsync(_ => { }, role: FolderRole.Sent);

        Assert.Equal(SenderStatus.Trusted, reader.Sender);
    }

    private async Task<QuaiMail.Core.ViewModels.ReaderViewModel> ReadFromMyselfAsync(Action<MimeKit.MimeMessage> change, string imapHost = "imap.example.org", FolderRole role = FolderRole.Inbox)
    {
        var account = AddAccount("alice@example.org");
        account = account with { Imap = new MailServer { Host = imapHost, Port = 993 } };
        _accounts.Save(account);
        _mail.Folders[account.Id] = [new MailFolderInfo("INBOX", "INBOX", 0, FolderRole.Inbox, true, 0, 1), new MailFolderInfo("Envoyés", "Envoyés", 0, FolderRole.Sent, true, 0, 1)];
        var folder = role == FolderRole.Sent ? "Envoyés" : "INBOX";
        _mail.Messages[folder] = [Header(2)];
        var message = From("Alice <alice@example.org>", Pixel);
        change(message);
        _mail.Contents[2] = message;
        var mailbox = Mailbox();
        await mailbox.LoadAsync();
        mailbox.SelectedItem = mailbox.Items.Single(i => i.Role == role);
        await WaitForAsync(() => !mailbox.Messages.IsLoading && mailbox.Messages.FolderName == folder && mailbox.Messages.Messages.Count == 1);
        mailbox.Messages.SelectedMessage = mailbox.Messages.Messages[0];
        await WaitForAsync(() => !mailbox.Reader.IsLoading && mailbox.Reader.Content is not null);
        return mailbox.Reader;
    }
}
