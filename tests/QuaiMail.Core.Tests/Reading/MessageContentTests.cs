using System.Text;
using MimeKit;
using QuaiMail.Core.Reading;

namespace QuaiMail.Core.Tests.Reading;

/// <summary>Ce qui est montré d'un mail reçu : corps, pièces jointes, y compris celles envoyées « dans le corps ».</summary>
public sealed class MessageContentTests
{
    [Fact]
    public void A_pdf_and_a_photo_sent_inline_by_apple_mail_are_listed_as_attachments()
    {
        // Structure réelle d'Apple Mail : pièces jointes « inline », glissées entre les morceaux du texte.
        var content = Parse("""
            From: Bob <bob@example.org>
            To: Alice <alice@example.org>
            Subject: Devis et photo
            MIME-Version: 1.0
            Content-Type: multipart/alternative; boundary=ALT

            --ALT
            Content-Type: text/plain; charset=utf-8

            Voici le devis.
            --ALT
            Content-Type: multipart/mixed; boundary=MIX

            --MIX
            Content-Type: text/html; charset=utf-8

            <html><body>Voici le devis.</body></html>
            --MIX
            Content-Type: application/pdf; name=devis.pdf
            Content-Disposition: inline; filename=devis.pdf
            Content-Transfer-Encoding: base64

            JVBERg==
            --MIX
            Content-Type: image/jpeg; name=IMG_0042.jpeg
            Content-Disposition: inline; filename=IMG_0042.jpeg
            Content-Id: <photo@apple>
            Content-Transfer-Encoding: base64

            /9j/
            --MIX
            Content-Type: text/html; charset=utf-8

            <html><body>Dites-moi si cela convient.</body></html>
            --MIX--
            --ALT--
            """);

        Assert.Equal(["devis.pdf", "IMG_0042.jpeg"], content.Attachments.Select(a => a.FileName));
        Assert.Equal(["application/pdf", "image/jpeg"], content.Attachments.Select(a => a.ContentType));
        Assert.Equal(4, content.Attachments[0].Size);
    }

    [Fact]
    public void The_text_that_follows_an_inline_attachment_is_shown_too()
    {
        var content = Parse("""
            From: Bob <bob@example.org>
            Subject: Photo
            MIME-Version: 1.0
            Content-Type: multipart/mixed; boundary=MIX

            --MIX
            Content-Type: text/plain; charset=utf-8

            Avant la photo.
            --MIX
            Content-Type: image/jpeg; name=IMG_1.jpeg
            Content-Disposition: inline; filename=IMG_1.jpeg
            Content-Transfer-Encoding: base64

            /9j/
            --MIX
            Content-Type: text/plain; charset=utf-8

            Après la photo.
            --MIX--
            """);

        Assert.Contains("Avant la photo.", content.Text, StringComparison.Ordinal);
        Assert.Contains("Après la photo.", content.Text, StringComparison.Ordinal);
        Assert.Contains("Après la photo.", content.BodyHtml(false).Html, StringComparison.Ordinal);
        Assert.Equal("IMG_1.jpeg", Assert.Single(content.Attachments).FileName);
    }

    [Fact]
    public void An_image_already_shown_in_the_body_is_not_listed_and_one_never_shown_is()
    {
        var builder = new BodyBuilder { HtmlBody = "<p>Logo : <img src=\"cid:logo%40example.org\"></p>", TextBody = "Logo" };
        builder.LinkedResources.Add("logo.png", new byte[] { 1, 2, 3 }).ContentId = "logo@example.org";
        builder.LinkedResources.Add("perdue.png", new byte[] { 4, 5 }).ContentId = "perdue@example.org";
        var content = MessageContent.FromMime(1, new MimeMessage([new MailboxAddress("Bob", "bob@example.org")], [], "Logo", builder.ToMessageBody()));

        Assert.Equal("perdue.png", Assert.Single(content.Attachments).FileName);
        Assert.Contains("/cid/logo%40example.org", content.BodyHtml(false).Html, StringComparison.Ordinal);
    }

    [Fact]
    public void A_mail_that_is_only_a_file_or_carries_another_mail_lists_it()
    {
        var only = Parse("""
            From: scanner@example.org
            Subject: Numérisation
            MIME-Version: 1.0
            Content-Type: application/pdf; name=scan.pdf
            Content-Transfer-Encoding: base64

            JVBERg==
            """);
        Assert.Equal("scan.pdf", Assert.Single(only.Attachments).FileName);

        var forwarded = Parse("""
            From: Bob <bob@example.org>
            Subject: Pour info
            MIME-Version: 1.0
            Content-Type: multipart/mixed; boundary=MIX

            --MIX
            Content-Type: text/plain

            Voir ci-joint.
            --MIX
            Content-Type: message/rfc822

            From: Zoé <zoe@example.org>
            Subject: Origine

            Bonjour
            --MIX--
            """);
        Assert.EndsWith(".eml", Assert.Single(forwarded.Attachments).FileName, StringComparison.Ordinal);
    }

    [Fact]
    public void The_two_versions_of_the_text_are_never_listed_as_attachments()
    {
        var content = MessageContent.FromMime(1, new MimeMessage([new MailboxAddress("Bob", "bob@example.org")], [], "Texte",
            new BodyBuilder { HtmlBody = "<p>Bonjour</p>", TextBody = "Bonjour" }.ToMessageBody()));

        Assert.Empty(content.Attachments);
        Assert.Equal("Bonjour", content.Text?.Trim());
    }

    internal static MessageContent Parse(string raw, uint uid = 1) =>
        MessageContent.FromMime(uid, MimeMessage.Load(new MemoryStream(Encoding.UTF8.GetBytes(raw.ReplaceLineEndings("\r\n")))));
}
