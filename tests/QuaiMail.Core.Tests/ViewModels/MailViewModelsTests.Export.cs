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
    public async Task The_complete_headers_are_shown_as_received_without_the_body()
    {
        var reader = await ShowAsync(Raw("Received: from a by b;\n\tTue, 1 Dec 2026 08:00:00 +0000\nAuthentication-Results: mx.example.org; dkim=pass\nFrom: lea@example.org\nSubject: =?utf-8?Q?=C3=89t=C3=A9?=\nContent-Type: text/plain\n\nLe corps.\n"));

        await reader.ShowHeadersAsync();

        var (title, text) = Assert.Single(_dialogs.ShownTexts);
        Assert.Equal("Reader_Headers", title);
        Assert.Equal("Received: from a by b;\r\n\tTue, 1 Dec 2026 08:00:00 +0000\r\nAuthentication-Results: mx.example.org; dkim=pass\r\nFrom: lea@example.org\r\nSubject: =?utf-8?Q?=C3=89t=C3=A9?=\r\nContent-Type: text/plain", text);
    }

    [Fact]
    public async Task The_text_size_is_kept_and_each_size_has_its_class()
    {
        var css = File.ReadAllText(Path.Combine(Path.GetDirectoryName(Reading.HtmlCleanerTests.TemplatePath())!, "mail.css"));
        Assert.All(QuaiMail.Core.Reading.ReaderPage.TextSizes.Where(s => s != 100), s => Assert.Contains($".mail-text-{s} ", css, StringComparison.Ordinal));

        var reader = await ShowAsync(Html(4, "<p>Bonjour</p>"));
        Assert.Contains("<main class=\"mail-body\">", reader.Page, StringComparison.Ordinal);
        var page = reader.PageNumber;
        reader.LargerText();
        Assert.Contains("<main class=\"mail-body mail-text-110\">", reader.Page, StringComparison.Ordinal);
        Assert.Equal(110, _settings.Current.ReaderTextSize);
        Assert.Equal(page + 1, reader.PageNumber);

        for (var i = 0; i < 20; i++)
        {
            reader.SmallerText();
        }

        Assert.Equal(80, _settings.Current.ReaderTextSize);
        reader.ResetTextSize();
        Assert.Contains("<main class=\"mail-body\">", reader.Page, StringComparison.Ordinal);

        // Fichier de réglages modifié à la main : la taille proposée la plus proche.
        var settings = new QuaiMail.Core.Models.AppSettings { ReaderTextSize = int.MinValue };
        settings.Normalize();
        Assert.Equal(80, settings.ReaderTextSize);
    }

    [Fact]
    public async Task The_printed_header_is_plain_text_from_the_mail()
    {
        var message = Html(4, "<p>Corps</p>");
        message.Subject = "<script>alert(1)</script> & devis";
        message.To.Add(new MailboxAddress("Alice", "alice@example.org"));

        var page = (await ShowAsync(message)).Page!;

        Assert.Contains("<div class=\"mail-print-subject\">&lt;script&gt;alert(1)&lt;/script&gt; &amp; devis</div>", page, StringComparison.Ordinal);
        Assert.Contains("Reader_PrintFrom(Bob &lt;bob@example.org&gt;)", page, StringComparison.Ordinal);
        Assert.DoesNotContain("<script", page, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("Reader_Cc", page, StringComparison.Ordinal);
    }

    [Fact]
    public async Task An_exported_mail_without_subject_still_has_a_name()
    {
        var reader = await ShowAsync(Raw("From: lea@example.org\n\nBonjour.\n"));
        await reader.ExportAsync();
        Assert.Equal("Reader_ExportName.eml", Assert.Single(Files.Suggested));
    }

    [Fact]
    public async Task Only_mails_that_choose_their_colors_leave_the_dark_theme()
    {
        Assert.Contains("mail-own-colors", (await ShowAsync(Html(4, "<div style=\"color:#222\">Bonjour</div>"))).Page, StringComparison.Ordinal);
    }

    [Fact]
    public async Task A_plain_text_mail_follows_the_theme()
    {
        var mail = new MimeKit.MimeMessage([new MimeKit.MailboxAddress("Bob", "bob@example.org")], [], "Objet", new MimeKit.TextPart("plain") { Text = "Bonjour, color: red" });
        Assert.DoesNotContain("mail-own-colors", (await ShowAsync(mail)).Page, StringComparison.Ordinal);
    }
}
