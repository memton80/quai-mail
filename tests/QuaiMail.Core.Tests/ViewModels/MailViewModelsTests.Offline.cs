using QuaiMail.Core.Mail;

namespace QuaiMail.Core.Tests.ViewModels;

/// <summary>Un mail déjà lu se relit sans connexion.</summary>
public sealed partial class MailViewModelsTests
{
    [Fact]
    public async Task A_mail_already_read_opens_without_connection_attachments_included()
    {
        var (mailbox, account) = await OpenInboxAsync();
        var builder = new MimeKit.BodyBuilder { HtmlBody = "<p>Voici le <b>devis</b>.</p>" };
        builder.Attachments.Add("devis.pdf", "%PDF"u8.ToArray());
        _mail.Contents[3] = new MimeKit.MimeMessage([new MimeKit.MailboxAddress("Léa", "lea@example.org")], [], "Devis", builder.ToMessageBody());
        mailbox.Messages.SelectedMessage = mailbox.Messages.Messages.Single(m => m.Uid == 3);
        await WaitForAsync(() => mailbox.Reader.Content?.Uid == 3 && !mailbox.Reader.IsLoading);
        await WaitForAsync(() => mailbox.Reader.IsRead);

        // Plus de réseau : un mail jamais ouvert dit pourquoi il manque, un mail déjà lu s'ouvre, sans erreur.
        _mail.Failure = new MailConnectionException(MailError.ConnectionFailed, "imap.example.org:993", "IMAP");
        mailbox.Messages.SelectedMessage = mailbox.Messages.Messages.Single(m => m.Uid == 1);
        await WaitForAsync(() => mailbox.Reader.Uid == 1 && !mailbox.Reader.IsLoading);
        Assert.True(mailbox.Reader.HasError);
        Assert.Null(mailbox.Reader.Content);

        mailbox.Messages.Messages.Single(m => m.Uid == 3).Header = Header(3);
        mailbox.Messages.SelectedMessage = mailbox.Messages.Messages.Single(m => m.Uid == 3);
        await WaitForAsync(() => mailbox.Reader.Content?.Uid == 3 && !mailbox.Reader.IsLoading);

        Assert.False(mailbox.Reader.HasError);
        Assert.Contains("<b>devis</b>", mailbox.Reader.Page, StringComparison.Ordinal);
        Files.Answer = _temp.File("devis.pdf");
        Assert.Equal(Files.Answer, await mailbox.Reader.SaveAttachmentAsync(Assert.Single(mailbox.Reader.Attachments)));
        Assert.Equal("%PDF", File.ReadAllText(Files.Answer));
        Assert.Equal(1, _mail.Calls.Count(c => c == "message INBOX 3"));

        // Demandé par l'utilisateur, un changement refusé se dit.
        await mailbox.Reader.ToggleFlagCommand.ExecuteAsync(null);
        Assert.True(mailbox.Reader.HasError);
        Assert.NotNull(_cache.GetContent(account.Id, "INBOX", 3));
    }

    /// <summary>La copie gardée est le mail reçu, octet pour octet : une signature se vérifie encore, l'original s'exporte.</summary>
    [Fact]
    public async Task The_kept_copy_is_the_received_mail_byte_for_byte()
    {
        const string raw = "Received: from a.example (a.example [192.0.2.1])\r\n\tby mx.example.org; Mon, 21 Dec 2026 10:00:00 +0100\r\n"
            + "From: =?utf-8?Q?L=C3=A9a?= <lea@example.org>\r\nTo: alice@example.org\r\nSubject:  Deux  espaces\r\nMIME-Version: 1.0\r\n"
            + "Content-Type: multipart/signed; micalg=pgp-sha256; protocol=\"application/pgp-signature\"; boundary=\"=-sig\"\r\n\r\n"
            + "Texte avant.\r\n--=-sig\r\nContent-Type: text/plain; charset=utf-8\r\nContent-Transfer-Encoding: quoted-printable\r\n\r\nLigne =\r\ncoup=C3=A9e  \r\n\r\n"
            + "--=-sig\r\nContent-Type: application/pgp-signature; name=signature.asc\r\n\r\n-----BEGIN PGP SIGNATURE-----\r\n\r\nabcd\r\n-----END PGP SIGNATURE-----\r\n--=-sig--\r\n";
        var content = QuaiMail.Core.Reading.MessageContent.FromMime(1, MimeKit.MimeMessage.Load(new MemoryStream(System.Text.Encoding.ASCII.GetBytes(raw))));

        using var copy = new MemoryStream();
        await content.WriteMessageAsync(copy);

        Assert.Equal(raw, System.Text.Encoding.ASCII.GetString(copy.ToArray()));
    }
}
