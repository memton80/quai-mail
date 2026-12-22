namespace QuaiMail.Core.Tests.ViewModels;

/// <summary>Mails chiffrés reçus : une explication, jamais une page blanche.</summary>
public sealed partial class MailViewModelsTests
{
    [Theory]
    [InlineData("OpenPgp", "encrypted.asc")]
    [InlineData("Smime", "smime.p7m")]
    [InlineData("SmimeSigned", "smime.p7m")]
    public async Task An_encrypted_mail_says_why_it_cannot_be_shown(string kind, string file)
    {
        var (mailbox, _) = await OpenInboxAsync();
        _mail.Contents[3] = Encrypted(kind);
        var reader = mailbox.Reader;

        mailbox.Messages.SelectedMessage = mailbox.Messages.Messages.Single(m => m.Uid == 3);
        await WaitForAsync(() => !reader.IsLoading && reader.Content is not null);

        Assert.True(reader.IsEncrypted);
        Assert.Equal(kind == "SmimeSigned" ? "Encrypted_SignedTitle" : "Encrypted_Title", reader.EncryptionTitle);
        Assert.Equal($"Encrypted_{kind}({file})", reader.EncryptionMessage);
        Assert.Equal(file, Assert.Single(reader.Attachments).FileName);

        // Un mail ordinaire ensuite : plus d'explication.
        mailbox.Messages.SelectedMessage = mailbox.Messages.Messages.Single(m => m.Uid == 1);
        await WaitForAsync(() => !reader.IsLoading && reader.Content?.Uid == 1);
        Assert.False(reader.IsEncrypted);
    }

    private static MimeKit.MimeMessage Encrypted(string kind)
    {
        var body = kind switch
        {
            "OpenPgp" => """
                Content-Type: multipart/encrypted; protocol="application/pgp-encrypted"; boundary=ENC

                --ENC
                Content-Type: application/pgp-encrypted
                Content-Description: PGP/MIME version identification

                Version: 1
                --ENC
                Content-Type: application/octet-stream; name="encrypted.asc"
                Content-Disposition: inline; filename="encrypted.asc"

                -----BEGIN PGP MESSAGE-----
                -----END PGP MESSAGE-----
                --ENC--
                """,
            "Smime" => "Content-Type: application/pkcs7-mime; smime-type=enveloped-data; name=smime.p7m\nContent-Transfer-Encoding: base64\n\nMIAG",
            _ => "Content-Type: application/x-pkcs7-mime; smime-type=signed-data; name=smime.p7m\nContent-Transfer-Encoding: base64\n\nMIAG",
        };
        var raw = "From: Bob <bob@example.org>\nSubject: Secret\nMIME-Version: 1.0\n" + body;
        return MimeKit.MimeMessage.Load(new MemoryStream(System.Text.Encoding.UTF8.GetBytes(raw.ReplaceLineEndings("\r\n"))));
    }
}
