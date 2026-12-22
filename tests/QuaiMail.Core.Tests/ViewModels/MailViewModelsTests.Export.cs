using MimeKit;
using QuaiMail.Core.Mail;
using QuaiMail.Core.Services;

namespace QuaiMail.Core.Tests.ViewModels;

/// <summary>Export du mail affiché, en-têtes complets, taille du texte et impression.</summary>
public sealed partial class MailViewModelsTests
{
    private async Task<QuaiMail.Core.ViewModels.ReaderViewModel> ShowAsync(MimeMessage message)
    {
        var (mailbox, _) = await OpenInboxAsync();
        _mail.Contents[4] = message;
        mailbox.Messages.SelectedMessage = mailbox.Messages.Messages[0];
        await WaitForAsync(() => mailbox.Reader.Content?.Uid == 4 && !mailbox.Reader.IsLoading);
        return mailbox.Reader;
    }

    private static MimeMessage Raw(string text) => MimeMessage.Load(new MemoryStream(System.Text.Encoding.UTF8.GetBytes(text.ReplaceLineEndings("\r\n"))));

    [Fact]
    public async Task The_whole_mail_is_exported_as_received()
    {
        const string received = "Received: from a by b;\r\n Tue, 1 Dec 2026 08:00:00 +0000\r\nX-Perso:  deux  espaces\r\nFrom: lea@example.org\r\nSubject: Devis 12/2026 : cuisine?\r\n\r\nBonjour.\r\n";
        var reader = await ShowAsync(Raw(received));
        Files.Answer = _temp.File("mail.eml");

        Assert.Equal(Files.Answer, await reader.ExportAsync());

        Assert.Equal("Devis 12-2026 _ cuisine_.eml", Assert.Single(Files.Suggested));
        Assert.Equal(received, File.ReadAllText(Files.Answer));
        Assert.Equal($"Reader_Exported({Files.Answer})", reader.SaveStatus);
        Assert.Single(Safety.Marked);

        // Annulé : rien n'est écrit ; bloqué par l'antivirus : retiré, et dit.
        Files.Answer = null;
        Assert.Null(await reader.ExportAsync());
        Assert.False(reader.HasSaveStatus);
        Files.Answer = _temp.File("bloqué.eml");
        Safety.Verdict = SavedFileVerdict.Blocked;
        Assert.Null(await reader.ExportAsync());
        Assert.False(File.Exists(Files.Answer));
        Assert.Equal(["Attachment_BlockedTitle"], _dialogs.Errors);
    }

    [Fact]
    public async Task An_exported_mail_without_subject_still_has_a_name()
    {
        var reader = await ShowAsync(Raw("From: lea@example.org\n\nBonjour.\n"));
        await reader.ExportAsync();
        Assert.Equal("Reader_ExportName.eml", Assert.Single(Files.Suggested));
    }
}
