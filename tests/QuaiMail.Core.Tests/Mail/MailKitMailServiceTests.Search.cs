using System.Text;
using QuaiMail.Core.Mail;
using QuaiMail.Core.Tests.Support;

namespace QuaiMail.Core.Tests.Mail;

/// <summary>Recherche sur le serveur avec ses filtres, et pièces jointes reconnues sans télécharger les mails.</summary>
public sealed partial class MailKitMailServiceTests
{
    [Fact]
    public async Task Search_filters_on_words_sender_days_and_attachments()
    {
        var ct = TestContext.Current.CancellationToken;
        var account = Account();
        _credentials.SetPassword(account.Id, _imap.Password);
        var folder = new FakeFolder("Factures");
        _imap.Folders.Add(folder);
        var noon = new DateTimeOffset(DateTime.SpecifyKind(new DateTime(2026, 12, 10, 12, 0, 0), DateTimeKind.Local));
        folder.Messages.Add(new FakeMessage(1, "Facture de gaz", "EDF", "facture@example.org", noon.AddDays(-30)) { Raw = WithAttachment("facture.pdf") });
        folder.Messages.Add(new FakeMessage(2, "Facture d'eau", "Mairie de Lyon", "eau@example.org", noon) { Raw = WithAttachment("eau.pdf") });
        folder.Messages.Add(new FakeMessage(3, "Relance facture", "Mairie de Lyon", "eau@example.org", noon.AddDays(1)));
        folder.Messages.Add(new FakeMessage(4, "Facture d'électricité", "EDF", "facture@example.org", noon.AddDays(2)) { Raw = WithAttachment("elec.pdf") });

        async Task<List<uint>> Find(MailSearch search) => [.. (await _service.SearchAsync(account, "Factures", search, 10, ct)).Select(h => h.Uid)];

        Assert.Equal([4u, 3u, 2u, 1u], await Find(new MailSearch { Text = "facture" }));
        Assert.Equal([2u], await Find(new MailSearch { Text = "eau facture", WithAttachment = true }));
        Assert.Equal([3u, 2u], await Find(new MailSearch { From = "mairie" }));
        Assert.Equal([4u, 2u, 1u], await Find(new MailSearch { WithAttachment = true }));
        Assert.Equal([3u, 2u], await Find(new MailSearch { Since = new DateOnly(2026, 12, 10), Until = new DateOnly(2026, 12, 11) }));
        Assert.Equal([1u], await Find(new MailSearch { Text = "facture", Until = new DateOnly(2026, 12, 9) }));
        Assert.Equal([4u], (await _service.SearchAsync(account, "Factures", new MailSearch { WithAttachment = true }, 1, ct)).Select(h => h.Uid));
        Assert.Empty(await Find(new MailSearch { From = "mairie", Since = new DateOnly(2026, 12, 12) }));
    }

    [Theory]
    [InlineData("Content-Type: text/plain\r\n\r\nTexte", false)]
    [InlineData("Content-Type: multipart/mixed; boundary=B\r\n\r\n--B\r\nContent-Type: text/plain\r\n\r\nTexte\r\n--B\r\nContent-Type: application/pdf; name=a.pdf\r\nContent-Disposition: attachment; filename=a.pdf\r\n\r\nX\r\n--B--", true)]
    [InlineData("Content-Type: multipart/mixed; boundary=B\r\n\r\n--B\r\nContent-Type: text/plain\r\n\r\nTexte\r\n--B\r\nContent-Type: image/jpeg; name=photo.jpeg\r\nContent-Disposition: inline; filename=photo.jpeg\r\nContent-Id: <p1>\r\n\r\nX\r\n--B--", true)]
    [InlineData("Content-Type: multipart/related; boundary=B\r\n\r\n--B\r\nContent-Type: text/html\r\n\r\n<img src=\"cid:logo\">\r\n--B\r\nContent-Type: image/png; name=logo.png\r\nContent-Disposition: inline; filename=logo.png\r\nContent-Id: <logo>\r\n\r\nX\r\n--B--", false)]
    [InlineData("Content-Type: multipart/alternative; boundary=B\r\n\r\n--B\r\nContent-Type: text/plain\r\n\r\nTexte\r\n--B\r\nContent-Type: text/html\r\n\r\n<p>Texte</p>\r\n--B--", false)]
    [InlineData("Content-Type: multipart/signed; micalg=pgp-sha256; protocol=\"application/pgp-signature\"; boundary=B\r\n\r\n--B\r\nContent-Type: text/plain\r\n\r\nTexte\r\n--B\r\nContent-Type: application/pgp-signature; name=signature.asc\r\n\r\nX\r\n--B--", false)]
    [InlineData("Content-Type: multipart/mixed; boundary=B\r\n\r\n--B\r\nContent-Type: text/plain\r\n\r\nTexte\r\n--B\r\nContent-Type: message/rfc822\r\n\r\nSubject: Transmis\r\nContent-Type: text/plain\r\n\r\nX\r\n--B--", true)]
    public async Task Attachments_are_known_from_the_structure_of_the_mail(string mime, bool expected)
    {
        var account = Account();
        _credentials.SetPassword(account.Id, _imap.Password);
        var folder = new FakeFolder("Structure");
        _imap.Folders.Add(folder);
        folder.Messages.Add(new FakeMessage(1, "Objet", "Léa", "lea@example.org", Newest)
        {
            Raw = Encoding.UTF8.GetBytes("From: lea@example.org\r\nSubject: Objet\r\nMessage-Id: <m2@example.org>\r\nIn-Reply-To: <m1@example.org>\r\nReferences: <m0@example.org> <m1@example.org>\r\nMIME-Version: 1.0\r\n" + mime + "\r\n"),
        });

        var header = Assert.Single((await _service.GetMessagesAsync(account, "Structure", 0, 10, ReadFilter.All, TestContext.Current.CancellationToken)).Messages);

        Assert.Equal(expected, header.HasAttachments);
        Assert.Equal(("m2@example.org", "m0@example.org m1@example.org"), (header.MessageId, header.Thread));
        Assert.DoesNotContain(_imap.Commands, c => c.Contains("BODY.PEEK[]", StringComparison.Ordinal));
    }

    [Fact]
    public async Task Headers_are_still_read_when_the_server_describes_a_mail_badly()
    {
        var account = Account();
        _credentials.SetPassword(account.Id, _imap.Password);
        _imap.BrokenStructure = true;

        var page = await _service.GetMessagesAsync(account, "INBOX", 0, 10, ReadFilter.All, TestContext.Current.CancellationToken);
        var filtered = await _service.GetMessagesAsync(account, "INBOX", 0, 10, ReadFilter.Unread, TestContext.Current.CancellationToken);

        Assert.Equal(10, page.Messages.Count);
        Assert.Equal("Message 120", page.Messages[0].Subject);
        Assert.Equal(10, filtered.Messages.Count);
    }

    [Fact]
    public async Task Previews_come_from_the_beginning_of_the_text_without_downloading_or_marking_the_mail()
    {
        var account = Account();
        _credentials.SetPassword(account.Id, _imap.Password);
        var folder = new FakeFolder("Apercus");
        _imap.Folders.Add(folder);
        static byte[] Mime(string rest) => Encoding.UTF8.GetBytes("From: lea@example.org\r\nSubject: Objet\r\nMIME-Version: 1.0\r\n" + rest + "\r\n");
        folder.Messages.Add(new FakeMessage(1, "Texte", "Léa", "lea@example.org", Newest) { Raw = Mime("Content-Type: text/plain; charset=utf-8\r\n\r\nBonjour,\r\n\r\n  voici   le\tdevis.") });
        folder.Messages.Add(new FakeMessage(2, "HTML", "Léa", "lea@example.org", Newest) { Raw = Mime("Content-Type: text/html; charset=utf-8\r\n\r\n<html><head><style>p { color: red }</style></head><body><p>Votre&nbsp;colis est <b>parti</b></p><p>\u200B\u200B Suivi</p></body></html>") });
        folder.Messages.Add(new FakeMessage(3, "Pièce", "Léa", "lea@example.org", Newest) { Raw = WithAttachment("plan.pdf") });
        folder.Messages.Add(new FakeMessage(4, "Long", "Léa", "lea@example.org", Newest) { Raw = Mime("Content-Type: text/plain; charset=utf-8\r\n\r\n" + string.Join(' ', Enumerable.Repeat("mot", 300))) });

        var details = (await _service.GetDetailsAsync(account, "Apercus", [1, 2, 3, 4], TestContext.Current.CancellationToken)).ToDictionary(d => d.Uid);

        Assert.Equal(("Bonjour, voici le devis.", false), (details[1].Preview, details[1].HasAttachments));
        Assert.Equal("Votre colis est parti Suivi", details[2].Preview);
        Assert.Equal(("Voici la pièce.", true), (details[3].Preview, details[3].HasAttachments));
        Assert.True(details[4].Preview.Length <= 200 && details[4].Preview.StartsWith("mot mot", StringComparison.Ordinal));
        Assert.All(folder.Messages, m => Assert.False(m.Seen));
        Assert.DoesNotContain(_imap.Commands, c => c.Contains("BODY.PEEK[]", StringComparison.Ordinal) || c.Contains("BODY[", StringComparison.Ordinal));
        Assert.Empty(await _service.GetDetailsAsync(account, "Apercus", [], TestContext.Current.CancellationToken));
    }

    [Fact]
    public async Task The_star_filter_is_searched_on_the_server()
    {
        var account = Account();
        _credentials.SetPassword(account.Id, _imap.Password);
        var inbox = _imap.Folder("INBOX");
        inbox.Messages[4] = inbox.Messages[4] with { Flagged = true };
        inbox.Messages[99] = inbox.Messages[99] with { Flagged = true };

        var page = await _service.GetMessagesAsync(account, "INBOX", 0, 10, ReadFilter.Flagged, TestContext.Current.CancellationToken);

        Assert.Equal((2, "100,5"), (page.Total, string.Join(',', page.Messages.Select(m => m.Uid))));
    }

    private static byte[] WithAttachment(string name) => Encoding.UTF8.GetBytes(
        $"From: x@example.org\r\nSubject: Objet\r\nMIME-Version: 1.0\r\nContent-Type: multipart/mixed; boundary=B\r\n\r\n--B\r\nContent-Type: text/plain\r\n\r\nVoici la pièce.\r\n"
        + $"--B\r\nContent-Type: application/pdf; name={name}\r\nContent-Disposition: attachment; filename={name}\r\n\r\n%PDF\r\n--B--\r\n");
}
