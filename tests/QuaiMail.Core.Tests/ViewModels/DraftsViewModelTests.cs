using QuaiMail.Core.Accounts;
using QuaiMail.Core.Drafts;
using QuaiMail.Core.Mail;
using QuaiMail.Core.Services;
using QuaiMail.Core.Storage;
using QuaiMail.Core.Tests.Support;
using QuaiMail.Core.ViewModels;

namespace QuaiMail.Core.Tests.ViewModels;

/// <summary>Liste des brouillons gardés, reprise depuis cet ordinateur et depuis le dossier Brouillons du serveur.</summary>
public sealed class DraftsViewModelTests : IDisposable
{
    private readonly TempDirectory _temp = new();
    private readonly AccountStore _accounts;
    private readonly DraftStore _drafts;
    private readonly FakeMailService _mail = new();
    private readonly FakeDialogService _dialogs = new();
    private readonly ShellViewModel _shell;
    private readonly ComposerViewModel _composer;
    private readonly DraftsViewModel _list;
    private readonly Account _account;

    public DraftsViewModelTests()
    {
        var paths = new AppPaths(_temp.Path);
        _accounts = new AccountStore(paths);
        _drafts = new DraftStore(paths);
        _shell = new ShellViewModel(_dialogs, new KeyStrings(), _drafts, new WindowStateStore(paths));
        _account = new Account
        {
            Address = "alice@example.org",
            UserName = "alice@example.org",
            Imap = new MailServer { Host = "imap.example.org", Port = 993 },
            Smtp = new MailServer { Host = "smtp.example.org", Port = 465 },
        };
        _accounts.Save(_account);
        _composer = new ComposerViewModel(_accounts, _drafts, _mail, _shell, _dialogs, new FakeFileDialogs(), new KeyStrings());
        _list = new DraftsViewModel(_drafts, _accounts, _mail, _shell, _composer, _dialogs, new KeyStrings());
    }

    public void Dispose() => _temp.Dispose();

    [Fact]
    public async Task Kept_drafts_are_listed_newest_first_without_the_open_one_and_resumed_from_there()
    {
        Assert.False(_list.HasDrafts);
        var old = Keep("Ancien", "Texte ancien");
        var recent = Keep("Récent", "Texte récent");
        _drafts.Save(new Draft());
        _list.Refresh();
        Assert.Equal(["Récent", "Ancien"], _list.Items.Select(i => i.Subject));
        Assert.Equal("Draft_KeptTitle(2)", _list.Title);
        Assert.StartsWith("lea@example.org · ", _list.Items[0].Details, StringComparison.Ordinal);

        Assert.True(await _list.ResumeAsync(_list.Items[1]));

        Assert.Equal((old.Id, "Texte ancien"), (_composer.Draft?.Id, _composer.Body));
        Assert.Equal(["Récent"], _list.Items.Select(i => i.Subject));

        // Reprendre l'autre : le message ouvert est d'abord proposé à « Garder » ; gardé, il revient dans la liste.
        _dialogs.DraftAnswers.Enqueue(DraftChoice.Cancel);
        Assert.False(await _list.ResumeAsync(_list.Items[0]));
        Assert.Equal(old.Id, _composer.Draft?.Id);
        _dialogs.DraftAnswers.Enqueue(DraftChoice.Keep);
        Assert.True(await _list.ResumeAsync(_list.Items[0]));
        Assert.Equal(recent.Id, _composer.Draft?.Id);
        Assert.Equal(["Ancien"], _list.Items.Select(i => i.Subject));
    }

    [Fact]
    public async Task Deleting_a_kept_draft_asks_first_and_removes_its_server_copy_too()
    {
        var draft = Keep("À jeter", "x", serverUid: 12);
        _list.Refresh();

        _dialogs.ConfirmAnswer = false;
        Assert.False(await _list.DeleteAsync(_list.Items[0]));
        Assert.NotNull(_drafts.Load(draft.Id));

        _dialogs.ConfirmAnswer = true;
        Assert.True(await _list.DeleteAsync(_list.Items[0]));
        Assert.Null(_drafts.Load(draft.Id));
        Assert.Equal([new ServerCopy("Brouillons", 12)], _mail.DeletedDrafts);
        Assert.False(_list.HasDrafts);
        Assert.All(_dialogs.Confirmations, c => Assert.True(c.Destructive));
    }

    [Fact]
    public async Task A_draft_written_elsewhere_is_resumed_whole_and_replaces_its_server_copy()
    {
        var builder = new MimeKit.BodyBuilder { TextBody = "Commencé sur le téléphone\r\n" };
        builder.Attachments.Add("plan.pdf", "%PDF"u8.ToArray());
        var message = new MimeKit.MimeMessage([new MimeKit.MailboxAddress("Alice", "alice@example.org")], [new MimeKit.MailboxAddress("Léa", "lea@example.org")], "Vacances", builder.ToMessageBody()) { InReplyTo = "origine@example.org" };
        message.Cc.Add(new MimeKit.MailboxAddress(string.Empty, "bob@example.org"));
        message.Bcc.Add(new MimeKit.MailboxAddress(string.Empty, "cache@example.org"));
        message.References.Add("origine@example.org");
        _mail.Contents[40] = message;

        Assert.True(await _composer.ResumeFromServerAsync(_account, "Brouillons", 40));

        Assert.Equal(("Léa <lea@example.org>", "bob@example.org", "cache@example.org", "Vacances"), (_composer.To, _composer.Cc, _composer.Bcc, _composer.Subject));
        Assert.Equal("Commencé sur le téléphone", _composer.Body);
        Assert.Equal("plan.pdf", Assert.Single(_composer.Attachments).FileName);
        Assert.Equal("origine@example.org", _composer.Draft!.InReplyTo);
        Assert.NotNull(_drafts.Load(_composer.Draft.Id));
        Assert.Empty(_mail.SavedDrafts);

        // La suite remplace cette copie-là, et l'envoi ne laisse rien derrière.
        _composer.Body += "\nTerminé ici";
        await _composer.AutoSaveAsync();
        Assert.Equal([new ServerCopy("Brouillons", 40)], _mail.DeletedDrafts);
        await _composer.SendCommand.ExecuteAsync(null);
        Assert.Contains("Terminé ici", Assert.Single(_mail.Sent).TextBody, StringComparison.Ordinal);
        Assert.Equal(new ServerCopy("Brouillons", 100), _mail.DeletedDrafts[^1]);
        Assert.Empty(_drafts.List());
    }

    [Fact]
    public async Task A_draft_also_kept_here_is_resumed_from_here_and_an_open_one_just_comes_back()
    {
        var kept = Keep("Gardé", "Version de cet ordinateur", serverUid: 40);

        Assert.True(await _composer.ResumeFromServerAsync(_account, "Brouillons", 40));
        Assert.Equal((kept.Id, "Version de cet ordinateur"), (_composer.Draft?.Id, _composer.Body));
        Assert.DoesNotContain(_mail.Calls, c => c.StartsWith("message ", StringComparison.Ordinal));

        _shell.SetDraftAside();
        Assert.True(await _composer.ResumeFromServerAsync(_account, "Brouillons", 40));
        Assert.True(_shell.ShowsDraft);
        Assert.Empty(_dialogs.AskedDrafts);
    }

    [Fact]
    public async Task A_draft_that_cannot_be_read_leaves_the_open_message_alone()
    {
        await _composer.NewAsync(null);
        _composer.Body = "En cours";
        _mail.Failure = new MailConnectionException(MailError.HostNotFound, "imap.example.org:993", "IMAP");

        Assert.False(await _composer.ResumeFromServerAsync(_account, "Brouillons", 40));

        Assert.Equal(["Draft_ResumeFailedTitle"], _dialogs.Errors);
        Assert.Equal("En cours", _composer.Body);
        Assert.Empty(_dialogs.AskedDrafts);
    }

    private Draft Keep(string subject, string body, uint? serverUid = null)
    {
        Thread.Sleep(15);
        var draft = new Draft { AccountId = _account.Id, To = "lea@example.org", Subject = subject, Body = body, ServerFolder = serverUid is null ? null : "Brouillons", ServerUid = serverUid };
        _drafts.Save(draft);
        return draft;
    }
}
