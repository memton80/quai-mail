using QuaiMail.Core.Accounts;
using QuaiMail.Core.Drafts;
using QuaiMail.Core.Mail;
using QuaiMail.Core.Outbox;
using QuaiMail.Core.Storage;
using QuaiMail.Core.Tests.Support;
using QuaiMail.Core.ViewModels;

namespace QuaiMail.Core.Tests.ViewModels;

/// <summary>Boîte d'envoi : un message envoyé sans connexion attend, part une seule fois, et peut être repris.</summary>
public sealed partial class OutboxTests : IDisposable
{
    private static readonly MailConnectionException Unreachable = new(MailError.HostNotFound, "smtp.example.org:465", "SMTP");

    private readonly TempDirectory _temp = new();
    private readonly AppPaths _paths;
    private readonly AccountStore _accounts;
    private readonly DraftStore _drafts;
    private readonly OutboxStore _store;
    private readonly FakeMailService _mail = new();
    private readonly FakeDialogService _dialogs = new();
    private readonly ShellViewModel _shell;
    private readonly ComposerViewModel _composer;
    private readonly Clock _time = new();
    private readonly Account _account;

    public OutboxTests()
    {
        _paths = new AppPaths(_temp.Path);
        _accounts = new AccountStore(_paths);
        _drafts = new DraftStore(_paths);
        _store = new OutboxStore(_paths);
        _shell = new ShellViewModel(_dialogs, new KeyStrings(), _drafts, new WindowStateStore(_paths));
        _account = new Account
        {
            Address = "alice@example.org",
            UserName = "alice@example.org",
            Imap = new MailServer { Host = "imap.example.org", Port = 993 },
            Smtp = new MailServer { Host = "smtp.example.org", Port = 465 },
        };
        _accounts.Save(_account);
        _composer = new ComposerViewModel(_accounts, _drafts, _mail, _shell, _dialogs, new FakeFileDialogs(), new KeyStrings(), _time, outbox: _store);
    }

    public void Dispose() => _temp.Dispose();

    [Fact]
    public async Task Without_connection_the_message_waits_then_leaves_once()
    {
        var outbox = Outbox();
        var id = await SendAsync("Hors connexion", Unreachable, sync: true);

        Assert.False(_composer.IsOpen);
        Assert.Equal("Composer_Queued", _composer.SentMessage);
        var row = Assert.Single(outbox.Items);
        Assert.Equal(("Hors connexion", true), (row.Subject, row.CanAct));
        Assert.StartsWith("lea@example.org, secret@example.org · Outbox_Offline(", row.Details, StringComparison.Ordinal);
        Assert.Empty(_mail.Sent);

        // Ni parmi les brouillons, ni rouvert au démarrage : l'utilisateur a cliqué sur Envoyer.
        Assert.False(new DraftsViewModel(_drafts, _accounts, _mail, _shell, _composer, _dialogs, new KeyStrings()).HasDrafts);
        Assert.False(_shell.ReopenKeptDraft());

        // Pas avant le prochain essai ; toujours injoignable : essais de plus en plus espacés.
        await outbox.ProcessAsync();
        Assert.Equal(0, _store.Load(id)!.Attempts);
        _time.Advance(TimeSpan.FromSeconds(31));
        await outbox.ProcessAsync();
        Assert.Equal((OutboxState.Waiting, 1, MailError.HostNotFound), (_store.Load(id)!.State, _store.Load(id)!.Attempts, _store.Load(id)!.Error));
        _time.Advance(TimeSpan.FromSeconds(31));
        await outbox.ProcessAsync();
        await outbox.ProcessAsync();
        Assert.Equal(2, _store.Load(id)!.Attempts);

        // La connexion revient : il part tout de suite, une fois, daté du départ, copie cachée comprise ; son brouillon s'en va.
        var sent = 0;
        outbox.Sent += (_, _) => sent++;
        _mail.SendFailure = null;
        await outbox.OnNetworkBackAsync();
        await outbox.OnNetworkBackAsync();

        var mail = Assert.Single(_mail.Sent);
        Assert.Equal("Hors connexion", mail.Subject);
        Assert.Equal("secret@example.org", mail.Bcc.Mailboxes.Single().Address);
        Assert.Equal(_time.GetUtcNow(), mail.Date);
        Assert.Equal((1, false, "Composer_Sent"), (sent, outbox.HasItems, _composer.SentMessage));
        Assert.Null(_drafts.Load(id));
        Assert.Contains(new ServerCopy("Brouillons", 100), _mail.DeletedDrafts);
        Assert.Empty(Directory.GetFiles(_paths.OutboxDirectory));
    }

    [Fact]
    public async Task A_refusal_or_a_cut_during_the_transfer_keeps_the_message_open_with_its_explanation()
    {
        var outbox = Outbox();
        await SendAsync("Refusé", new MailConnectionException(MailError.Protocol, "smtp.example.org:465", "SMTP"));
        Assert.True(_composer.IsOpen);
        Assert.StartsWith("MailError_Format(", _composer.ErrorMessage, StringComparison.Ordinal);

        _mail.SendFailure = new MailConnectionException(MailError.ConnectionFailed, "smtp.example.org:465", "SMTP") { MayHaveBeenSent = true };
        await _composer.SendCommand.ExecuteAsync(null);
        Assert.True(_composer.IsOpen);
        Assert.Equal("Composer_MayHaveBeenSent", _composer.ErrorMessage);
        Assert.False(outbox.HasItems);
    }

    [Fact]
    public async Task What_the_server_refuses_or_may_have_received_is_never_retried_alone()
    {
        var outbox = Outbox();
        var id = await SendAsync("Refusé plus tard", Unreachable);
        _mail.SendFailure = new MailConnectionException(MailError.Authentication, "smtp.example.org:465", "SMTP");
        await outbox.OnNetworkBackAsync();
        Assert.EndsWith("Outbox_Failed(MailError_Authentication)", outbox.Items[0].Details, StringComparison.Ordinal);

        _mail.SendFailure = null;
        _time.Advance(TimeSpan.FromDays(1));
        await outbox.ProcessAsync();
        await outbox.OnNetworkBackAsync();
        Assert.Empty(_mail.Sent);

        // Coupure pendant la remise : la question d'abord, « Annuler » n'envoie rien.
        _mail.SendFailure = new MailConnectionException(MailError.Timeout, "smtp.example.org:465", "SMTP") { MayHaveBeenSent = true };
        await outbox.SendNowAsync(outbox.Items[0]);
        Assert.Empty(_dialogs.Confirmations);
        Assert.EndsWith("Outbox_Uncertain", outbox.Items[0].Details, StringComparison.Ordinal);
        _mail.SendFailure = null;
        _dialogs.ConfirmAnswer = false;
        await outbox.SendNowAsync(outbox.Items[0]);
        Assert.Empty(_mail.Sent);
        Assert.Equal("Outbox_ResendTitle", Assert.Single(_dialogs.Confirmations).Title);

        _dialogs.ConfirmAnswer = true;
        await outbox.SendNowAsync(outbox.Items[0]);
        Assert.Single(_mail.Sent);
        Assert.Null(_store.Load(id));
    }

    [Fact]
    public async Task A_transfer_interrupted_by_a_crash_is_shown_not_sent_again()
    {
        var id = await SendAsync("Coupure de courant", Unreachable);
        var item = _store.Load(id)!;
        item.State = OutboxState.Sending;
        _store.Save(item);
        _mail.SendFailure = null;

        var outbox = Outbox();
        _time.Advance(TimeSpan.FromDays(1));
        await outbox.ProcessAsync();
        await outbox.OnNetworkBackAsync();

        Assert.Empty(_mail.Sent);
        Assert.EndsWith("Outbox_Uncertain", Assert.Single(outbox.Items).Details, StringComparison.Ordinal);
    }

    [Fact]
    public async Task A_waiting_message_goes_back_to_the_composer_and_no_longer_leaves()
    {
        var outbox = Outbox();
        var id = await SendAsync("À corriger", Unreachable);
        _mail.SendFailure = null;

        Assert.True(await outbox.EditAsync(outbox.Items[0]));

        Assert.Equal((id, "À corriger", "Texte"), (_composer.Draft?.Id, _composer.Subject, _composer.Body));
        Assert.False(outbox.HasItems);
        _time.Advance(TimeSpan.FromDays(1));
        await outbox.ProcessAsync();
        Assert.Empty(_mail.Sent);
        Assert.False(_drafts.Load(id)!.IsQueued);

        // Un nouveau clic sur Envoyer l'envoie.
        await _composer.SendCommand.ExecuteAsync(null);
        Assert.Single(_mail.Sent);
    }

    [Fact]
    public async Task Closing_says_that_messages_are_still_waiting_and_a_removed_account_is_explained()
    {
        var outbox = Outbox();
        Assert.True(await outbox.ConfirmCloseAsync());
        Assert.Empty(_dialogs.Confirmations);
        await SendAsync("En attente", Unreachable);
        _dialogs.ConfirmAnswer = false;
        Assert.False(await outbox.ConfirmCloseAsync());
        Assert.Equal("Outbox_CloseMessage(1)", Assert.Single(_dialogs.Confirmations).Message);

        _accounts.Remove(_account.Id);
        _mail.SendFailure = null;
        await outbox.SendNowAsync(outbox.Items[0]);
        Assert.Empty(_mail.Sent);
        Assert.EndsWith("Outbox_NoAccount", outbox.Items[0].Details, StringComparison.Ordinal);
    }

    [Fact]
    public async Task A_queued_draft_whose_outbox_message_is_gone_is_a_draft_again()
    {
        var id = await SendAsync("Boîte d'envoi effacée", Unreachable);
        Directory.Delete(_paths.OutboxDirectory, recursive: true);

        Assert.False(Outbox().HasItems);
        Assert.False(_drafts.Load(id)!.IsQueued);
        Assert.True(_shell.ReopenKeptDraft());
    }

    private OutboxViewModel Outbox() => new(_store, _drafts, _accounts, _mail, _composer, _dialogs, new KeyStrings(), _time);

    private async Task<string> SendAsync(string subject, MailConnectionException? failure, bool sync = false)
    {
        await _composer.NewAsync(_account.Id);
        _composer.To = "lea@example.org";
        _composer.Bcc = "secret@example.org";
        _composer.Subject = subject;
        _composer.Body = "Texte";
        if (sync)
        {
            await _composer.SyncServerAsync();
        }

        var id = _composer.Draft!.Id;
        _mail.SendFailure = failure;
        await _composer.SendCommand.ExecuteAsync(null);
        return id;
    }

    private sealed class Clock : TimeProvider
    {
        private DateTimeOffset _now = new(2026, 12, 22, 9, 0, 0, TimeSpan.Zero);

        public override DateTimeOffset GetUtcNow() => _now;

        public void Advance(TimeSpan by) => _now += by;
    }
}
