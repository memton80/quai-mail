using QuaiMail.Core.Mail;
using QuaiMail.Core.Storage;
using QuaiMail.Core.ViewModels;

namespace QuaiMail.Core.Tests.ViewModels;

/// <summary>Quelques secondes pour annuler un envoi.</summary>
public sealed partial class OutboxTests
{
    [Fact]
    public async Task A_message_can_be_taken_back_during_the_delay_then_leaves_alone()
    {
        var (outbox, composer) = WithUndo(10);
        await ComposeAsync(composer, "À relire");
        Assert.False(composer.IsOpen);
        Assert.Null(composer.SentMessage);
        Assert.Equal("Outbox_Undo(À relire,10)", outbox.UndoText);
        Assert.False(outbox.HasItems);
        _time.Advance(TimeSpan.FromSeconds(4.2));
        await outbox.TickAsync();
        Assert.Equal("Outbox_Undo(À relire,6)", outbox.UndoText);
        Assert.Empty(_mail.Sent);

        await outbox.UndoCommand.ExecuteAsync(null);
        Assert.Equal(("À relire", "Texte", true, false), (composer.Subject, composer.Body, composer.IsOpen, outbox.CanUndo));
        _time.Advance(TimeSpan.FromMinutes(1));
        await outbox.TickAsync();
        Assert.Empty(_mail.Sent);

        await composer.SendCommand.ExecuteAsync(null);
        _time.Advance(TimeSpan.FromSeconds(10));
        await outbox.TickAsync();
        Assert.Equal("À relire", Assert.Single(_mail.Sent).Subject);
        Assert.Equal((false, "Composer_Sent"), (outbox.CanUndo, composer.SentMessage));
        Assert.Empty(_drafts.List());
    }

    [Fact]
    public async Task Closing_the_app_sends_at_once_and_a_delay_of_zero_sends_directly()
    {
        var (outbox, composer) = WithUndo(30);
        await ComposeAsync(composer, "Avant de partir");
        await outbox.FlushAsync();
        Assert.Single(_mail.Sent);
        Assert.True(await outbox.ConfirmCloseAsync());
        Assert.Empty(_dialogs.Confirmations);

        var (direct, immediate) = WithUndo(0);
        await ComposeAsync(immediate, "Direct");
        Assert.Equal(2, _mail.Sent.Count);
        Assert.False(direct.CanUndo);
    }

    [Fact]
    public async Task A_message_refused_after_the_delay_comes_back_with_the_reason()
    {
        var (outbox, composer) = WithUndo(5);
        _mail.SendFailure = new MailConnectionException(MailError.Protocol, "smtp.example.org:465", "SMTP");
        await ComposeAsync(composer, "Refusé");
        _time.Advance(TimeSpan.FromSeconds(5));
        await outbox.TickAsync();
        Assert.Equal((true, "Refusé"), (composer.IsOpen, composer.Subject));
        Assert.StartsWith("MailError_Format(SMTP", composer.ErrorMessage, StringComparison.Ordinal);
        Assert.False(outbox.HasItems);

        // Un autre message est ouvert : il n'est pas dérangé, un bandeau le dit et le message refusé attend.
        await composer.SendCommand.ExecuteAsync(null);
        await composer.NewAsync(_account.Id);
        composer.Subject = "Autre";
        _time.Advance(TimeSpan.FromSeconds(5));
        await outbox.TickAsync();
        Assert.Equal("Autre", composer.Subject);
        Assert.StartsWith("Outbox_NotSent(Refusé,MailError_Format(SMTP", outbox.Notice, StringComparison.Ordinal);
        Assert.Single(outbox.Items);
        outbox.HasNotice = false;
        Assert.Null(outbox.Notice);
    }

    [Fact]
    public async Task Without_connection_the_undone_delay_ends_in_the_outbox()
    {
        var (outbox, composer) = WithUndo(5);
        _mail.SendFailure = Unreachable;
        await ComposeAsync(composer, "Dans le train");
        _time.Advance(TimeSpan.FromSeconds(5));
        await outbox.TickAsync();
        Assert.Equal((false, true, "Composer_Queued"), (outbox.CanUndo, outbox.HasItems, composer.SentMessage));

        _mail.SendFailure = null;
        await outbox.OnNetworkBackAsync();
        Assert.Single(_mail.Sent);
    }

    private (OutboxViewModel Outbox, ComposerViewModel Composer) WithUndo(int seconds)
    {
        var settings = new JsonSettingsService(_paths);
        settings.Update(s => s.UndoSendSeconds = seconds);
        var composer = new ComposerViewModel(_accounts, _drafts, _mail, _shell, _dialogs, new Support.FakeFileDialogs(), new Support.KeyStrings(), _time, outbox: _store, settings: settings);
        return (new OutboxViewModel(_store, _drafts, _accounts, _mail, composer, _dialogs, new Support.KeyStrings(), _time), composer);
    }

    private async Task ComposeAsync(ComposerViewModel composer, string subject)
    {
        Assert.True(await composer.NewAsync(_account.Id));
        composer.To = "lea@example.org";
        composer.Subject = subject;
        composer.Body = "Texte";
        await composer.SendCommand.ExecuteAsync(null);
    }
}
