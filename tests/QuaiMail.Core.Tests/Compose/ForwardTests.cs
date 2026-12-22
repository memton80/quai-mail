using MimeKit;
using QuaiMail.Core.Accounts;
using QuaiMail.Core.Compose;
using QuaiMail.Core.Drafts;
using QuaiMail.Core.Reading;
using QuaiMail.Core.Storage;
using QuaiMail.Core.Tests.Support;
using QuaiMail.Core.ViewModels;

namespace QuaiMail.Core.Tests.Compose;

/// <summary>Transfert d'un mail HTML : mise en forme et images gardées, contenu dangereux retiré, version texte à côté.</summary>
public sealed class ForwardTests : IDisposable
{
    private readonly TempDirectory _temp = new();
    private readonly AppPaths _paths;
    private readonly AccountStore _accounts;
    private readonly DraftStore _drafts;
    private readonly FakeMailService _mail = new();
    private readonly ShellViewModel _shell;
    private readonly ComposerViewModel _composer;
    private readonly Account _account = new()
    {
        Address = "alice@example.org",
        DisplayName = "Alice",
        UserName = "alice@example.org",
        Imap = new MailServer { Host = "imap.example.org", Port = 993 },
        Smtp = new MailServer { Host = "smtp.example.org", Port = 465 },
    };

    public ForwardTests()
    {
        _paths = new AppPaths(_temp.Path);
        _accounts = new AccountStore(_paths);
        _accounts.Save(_account);
        _drafts = new DraftStore(_paths);
        var dialogs = new FakeDialogService();
        _shell = new ShellViewModel(dialogs, new KeyStrings(), _drafts, new WindowStateStore(_paths));
        _composer = new ComposerViewModel(_accounts, _drafts, _mail, _shell, dialogs, new FakeFileDialogs(), new KeyStrings());
    }

    public void Dispose() => _temp.Dispose();

    [Fact]
    public async Task A_forwarded_html_mail_keeps_its_formatting_its_images_and_its_attachments()
    {
        Assert.True(await _composer.ForwardAsync(Original(), _account));
        Assert.True(_composer.HasQuoted);
        Assert.Equal("Composer_Quoted(De : Léa <lea@example.org>)", _composer.QuotedTitle);
        Assert.Equal(string.Empty, _composer.Body);
        Assert.Equal(["plan.pdf"], _composer.Attachments.Select(a => a.FileName));

        // Relu depuis le disque, comme après une mise à jour.
        _composer.To = "bob@example.org";
        _composer.Body = "Bonjour <Bob>,\nvoir https://example.org/a";
        _composer.SaveLocal();
        var id = _composer.Draft!.Id;
        _shell.CurrentDraft = null;
        Assert.True(await _composer.ResumeAsync(id));
        Assert.True(_composer.HasQuoted);
        await _composer.SendCommand.ExecuteAsync(null);

        var sent = Assert.Single(_mail.Sent);
        var html = sent.HtmlBody;
        Assert.Contains("Bonjour &lt;Bob&gt;", html, StringComparison.Ordinal);
        Assert.Contains("<a href=\"https://example.org/a\"", html, StringComparison.Ordinal);
        Assert.Contains("De : L", html, StringComparison.Ordinal);
        Assert.Contains("<b>en gras</b>", html, StringComparison.Ordinal);
        Assert.Contains("src=\"cid:Logo@Example.org\"", html, StringComparison.Ordinal);
        Assert.Contains("https://images.example/photo.jpg", html, StringComparison.Ordinal);
        foreach (var refused in new[] { "script", "alert", "onclick", "<form", "iframe", "javascript:" })
        {
            Assert.DoesNotContain(refused, html, StringComparison.OrdinalIgnoreCase);
        }

        // Version texte complète pour les logiciels qui ne lisent pas le HTML.
        Assert.Contains("Bonjour <Bob>,", sent.TextBody, StringComparison.Ordinal);
        Assert.Contains("---------- Message transféré ----------", sent.TextBody, StringComparison.Ordinal);
        Assert.Contains("Texte en gras", sent.TextBody, StringComparison.Ordinal);

        // Chez le destinataire : l'image s'affiche dans le corps, seul le PDF est une pièce jointe.
        var received = MessageContent.FromMime(1, sent);
        Assert.Equal(["plan.pdf"], received.Attachments.Select(a => a.FileName));
        Assert.Equal([1, 2, 3], (await received.GetImageAsync("Logo@Example.org"))!.Value.Data);
        Assert.Contains(HtmlCleaner.ContentIdUrl("Logo@Example.org"), received.BodyHtml(allowRemoteImages: false).Html, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public async Task The_original_can_become_editable_text_or_be_removed_with_its_images()
    {
        await _composer.ForwardAsync(Original(), _account);
        _composer.Body = "Mon avis";
        _composer.QuoteAsTextCommand.Execute(null);

        Assert.False(_composer.HasQuoted);
        Assert.StartsWith("Mon avis\n\n---------- Message transféré ----------\nDe : Léa <lea@example.org>\n", _composer.Body, StringComparison.Ordinal);
        var saved = _drafts.Load(_composer.Draft!.Id)!;
        Assert.Null(saved.Quoted);
        Assert.Equal(["plan.pdf"], saved.Attachments.Select(a => a.FileName));
        _composer.To = "bob@example.org";
        await _composer.SendCommand.ExecuteAsync(null);
        Assert.Null(_mail.Sent[^1].HtmlBody);

        await _composer.ForwardAsync(Original(), _account);
        _composer.RemoveQuotedCommand.Execute(null);
        Assert.Equal((false, string.Empty), (_composer.HasQuoted, _composer.Body));
        Assert.Single(_composer.Attachments);
    }

    [Fact]
    public async Task A_plain_text_mail_is_still_forwarded_as_editable_text()
    {
        var original = MessageContent.FromMime(1, new MimeMessage([new MailboxAddress("Léa", "lea@example.org")], [new MailboxAddress("Alice", "alice@example.org")], "Note", new TextPart("plain") { Text = "Texte brut" }));
        await _composer.ForwardAsync(original, _account);

        Assert.False(_composer.HasQuoted);
        Assert.Contains("À : Alice <alice@example.org>\n\nTexte brut", _composer.Body, StringComparison.Ordinal);
    }

    private static MessageContent Original()
    {
        var builder = new BodyBuilder
        {
            TextBody = "Texte en gras",
            HtmlBody = """
                <html><body onclick="alert(1)"><p>Texte <b>en gras</b></p><img src="cid:Logo@Example.org"><img src="https://images.example/photo.jpg">
                <script>alert(2)</script><iframe src="https://evil.example"></iframe><form action="https://evil.example"><input></form><a href="javascript:alert(3)">lien</a></body></html>
                """,
        };
        builder.LinkedResources.Add("logo.png", [1, 2, 3], new ContentType("image", "png")).ContentId = "Logo@Example.org";
        builder.Attachments.Add("plan.pdf", "%PDF"u8.ToArray());
        return MessageContent.FromMime(1, new MimeMessage([new MailboxAddress("Léa", "lea@example.org")], [new MailboxAddress("Alice", "alice@example.org")], "Plan", builder.ToMessageBody()));
    }
}
