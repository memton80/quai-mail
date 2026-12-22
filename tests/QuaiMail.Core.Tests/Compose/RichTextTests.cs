using MimeKit;
using QuaiMail.Core.Accounts;
using QuaiMail.Core.Compose;
using QuaiMail.Core.Drafts;
using QuaiMail.Core.Reading;
using QuaiMail.Core.Storage;
using QuaiMail.Core.Tests.Support;
using QuaiMail.Core.ViewModels;

namespace QuaiMail.Core.Tests.Compose;

/// <summary>Texte mis en forme : gras, listes, images.</summary>
public sealed class RichTextTests : IDisposable
{
    private readonly TempDirectory _temp = new();
    private readonly AppPaths _paths;
    private readonly AccountStore _accounts;
    private readonly DraftStore _drafts;
    private readonly FakeMailService _mail = new();
    private readonly FakeDialogService _dialogs = new();
    private readonly ShellViewModel _shell;
    private readonly Account _account = new()
    {
        Address = "alice@example.org",
        UserName = "alice",
        Signature = "Alice",
        Imap = new MailServer { Host = "imap.example.org", Port = 993 },
        Smtp = new MailServer { Host = "smtp.example.org", Port = 465 },
    };

    public RichTextTests()
    {
        _paths = new AppPaths(_temp.Path);
        _accounts = new AccountStore(_paths);
        _accounts.Save(_account);
        _drafts = new DraftStore(_paths);
        _shell = new ShellViewModel(_dialogs, new KeyStrings(), _drafts, new WindowStateStore(_paths));
    }

    public void Dispose() => _temp.Dispose();

    private ComposerViewModel Composer() => new(_accounts, _drafts, _mail, _shell, _dialogs, new FakeFileDialogs(), new KeyStrings());

    private static readonly RichText Sample = new(
    [
        new RichParagraph([new RichRun("Bonjour "), new RichRun("à tous", Bold: true), new RichRun(" !")]),
        new RichParagraph([]),
        new RichParagraph([new RichRun("un", Italic: true)], RichList.Bullet),
        new RichParagraph([new RichRun("deux", Underline: true, Bold: true)], RichList.Bullet),
        new RichParagraph([new RichRun("étape A")], RichList.Number),
        new RichParagraph([new RichRun("étape B")], RichList.Number),
        new RichParagraph([new RichRun("a < b & \"c\"   https://example.org/x?y=1&z=2.")]),
    ]);

    [Fact]
    public void Text_and_html_say_the_same_thing_and_read_back_identically()
    {
        Assert.Equal("Bonjour à tous !\n\n• un\n• deux\n1. étape A\n2. étape B\na < b & \"c\"   https://example.org/x?y=1&z=2.", Sample.ToPlainText());
        Assert.Equal(
            "<div>Bonjour <b>à tous</b> !</div>\n<div><br></div>\n<ul>\n<li><i>un</i></li>\n<li><b><u>deux</u></b></li>\n</ul>\n<ol>\n<li>étape A</li>\n<li>étape B</li>\n</ol>\n"
            + "<div>a &lt; b &amp; &quot;c&quot; &nbsp; <a href=\"https://example.org/x?y=1&amp;z=2\">https://example.org/x?y=1&amp;z=2</a>.</div>\n",
            Sample.ToHtml());
        Assert.Equal(Sample.ToHtml(), RichText.FromHtml(Sample.ToHtml()).ToHtml());
        Assert.Equal(Sample.ToPlainText(), RichText.FromHtml(Sample.ToHtml()).ToPlainText());
        Assert.False(Sample.IsPlain);

        const string plain = "  retrait\n\n> cité\nfin ";
        Assert.True(RichText.FromPlainText(plain).IsPlain);
        Assert.Equal(plain, RichText.FromHtml(RichText.FromPlainText(plain).ToHtml()).ToPlainText());
        Assert.Equal(string.Empty, RichText.FromHtml(string.Empty).ToPlainText());
    }

    [Fact]
    public void Html_from_another_program_keeps_its_text_and_what_can_be_written_here()
    {
        var text = RichText.FromHtml("""
            <html><head><style>p { color: red }</style></head><body>
            <h2>Titre</h2><p>Un <span style="font-weight: 700; color: red">mot</span>
               et <em>un autre</em>.<br>Suite <a href="https://example.org/">ici</a></p>
            <table><tr><td>Case</td></tr></table><ul><li>point<ol><li>sous-point</li></ol></li></ul>
            <script>alert(1)</script><img src="https://pixel.example/x.gif"></body></html>
            """);
        Assert.Equal("Titre\nUn mot et un autre.\nSuite ici <https://example.org/>\nCase\n• point\n1. sous-point", text.ToPlainText());
        Assert.Contains("<b>mot</b> et <i>un autre</i>.", text.ToHtml(), StringComparison.Ordinal);
        Assert.DoesNotContain("pixel", text.ToHtml(), StringComparison.Ordinal);
    }

    [Fact]
    public void A_change_made_elsewhere_keeps_the_format_of_the_other_lines()
    {
        var text = new RichText([new RichParagraph([new RichRun("Gras", Bold: true)]), new RichParagraph([]), new RichParagraph([new RichRun("-- ")]), new RichParagraph([new RichRun("Alice")]), new RichParagraph([new RichRun("fin", Italic: true)])]);
        Assert.Equal("<div><b>Gras</b></div>\n<div><br></div>\n<div>--&nbsp;</div>\n<div>Bob</div>\n<div>Boutique</div>\n<div><i>fin</i></div>\n",
            text.WithPlainText("Gras\n\n-- \nBob\nBoutique\nfin").ToHtml().Replace("<div>-- </div>", "<div>--&nbsp;</div>", StringComparison.Ordinal));
        Assert.Equal(text.ToHtml(), text.WithPlainText(text.ToPlainText()).ToHtml());
        Assert.True(text.WithPlainText("autre").IsPlain);
        Assert.Equal("Gras", text.WithPlainText("Gras").ToPlainText());
    }

    [Fact]
    public async Task Typing_with_format_is_kept_in_the_draft_and_sent_in_both_versions()
    {
        var composer = Composer();
        var replaced = 0;
        await composer.NewAsync(null);
        composer.ContentReplaced += (_, _) => replaced++;
        (composer.To, composer.Subject) = ("lea@example.org", "Photos");
        var (id, path) = (await composer.AddImageAsync("plage.png", (s, ct) => s.WriteAsync(new byte[] { 1, 2, 3 }, ct).AsTask()))!.Value;
        var unused = (await composer.AddImageAsync("retirée.png", (s, ct) => s.WriteAsync(new byte[] { 9 }, ct).AsTask()))!.Value;
        Assert.Equal(path, composer.ImagePath(id));
        Assert.False(composer.HasAttachments);

        composer.Type(new RichText([new RichParagraph([new RichRun("La "), new RichRun("plage", Bold: true)]), new RichParagraph([new RichRun("", Image: id, Width: 320)]), .. composer.Content.Paragraphs]));
        Assert.Equal(0, replaced);
        Assert.StartsWith("La plage\n[image]\n", composer.Body, StringComparison.Ordinal);
        composer.SaveLocal();
        var draftId = composer.Draft!.Id;

        // Repris plus tard : la mise en forme et l'image sont là.
        _shell.CurrentDraft = null;
        await composer.ResumeAsync(draftId);
        Assert.Contains($"<img src=\"cid:{id}\" width=\"320\" alt=\"\">", composer.Content.ToHtml(), StringComparison.Ordinal);
        Assert.Equal(1, composer.Content.Paragraphs.SelectMany(p => p.Runs).Count(r => r.Bold));

        await composer.SendAsync();
        var sent = Assert.Single(_mail.Sent);
        Assert.StartsWith("La plage", sent.TextBody, StringComparison.Ordinal);
        Assert.Contains("<div>La <b>plage</b></div>", sent.HtmlBody, StringComparison.Ordinal);
        Assert.DoesNotContain("style", sent.HtmlBody, StringComparison.OrdinalIgnoreCase);
        Assert.Equal([id], sent.BodyParts.OfType<MimePart>().Where(p => p.ContentType.MediaType == "image").Select(p => p.ContentId));
        Assert.DoesNotContain(sent.BodyParts, p => p.ContentId == unused.Id);
    }

    [Fact]
    public async Task Without_format_the_message_stays_plain_and_the_signature_follows_the_sender()
    {
        _accounts.Save(_account with { Id = "2", Address = "bob@example.org", Signature = "Bob" });
        var composer = Composer();
        await composer.NewAsync(_account.Id);
        composer.Type(RichText.FromPlainText("Texte" + composer.Body));
        Assert.Null(composer.Draft!.BodyHtml);
        composer.Type(new RichText([new RichParagraph([new RichRun("Texte", Bold: true)]), .. composer.Content.Paragraphs.Skip(1)]));

        composer.AccountIndex = 1;
        Assert.Contains("<div><b>Texte</b></div>", composer.Draft.BodyHtml, StringComparison.Ordinal);
        Assert.Contains("<div>Bob</div>", composer.Draft.BodyHtml, StringComparison.Ordinal);
        Assert.DoesNotContain("Alice", composer.Draft.BodyHtml, StringComparison.Ordinal);

        composer.Type(RichText.FromPlainText("Simple"));
        (composer.To, composer.Subject) = ("lea@example.org", "Simple");
        await composer.SendAsync();
        Assert.Null(_mail.Sent.Single().HtmlBody);
        Assert.IsType<TextPart>(_mail.Sent.Single().Body);
    }

    [Fact]
    public async Task A_draft_written_elsewhere_comes_back_with_its_format_and_images()
    {
        var builder = new BodyBuilder { TextBody = "Bonjour", HtmlBody = "<p>Bonjour <strong>Léa</strong></p><p><img src=\"cid:photo@ailleurs\" width=\"200\"></p>" };
        builder.LinkedResources.Add("photo.png", new byte[] { 1, 2 }, new ContentType("image", "png")).ContentId = "photo@ailleurs";
        var content = MessageContent.FromMime(7, new MimeMessage([new MailboxAddress("Alice", "alice@example.org")], [], "Brouillon", builder.ToMessageBody()));

        var draft = await DraftImporter.FromMessageAsync(content, _account, "Brouillons", _drafts, TestContext.Current.CancellationToken);

        Assert.Equal("Bonjour Léa\n[image]", draft.Body);
        var image = Assert.Single(draft.Attachments);
        Assert.True(RichText.IsOwnImage(image.ContentId));
        Assert.Contains($"<img src=\"cid:{image.ContentId}\" width=\"200\"", draft.BodyHtml, StringComparison.Ordinal);
        Assert.Single(MessageComposer.Build(_account, draft, _drafts, forSending: false).BodyParts.OfType<MimePart>(), p => p.ContentId == image.ContentId);
    }
}
