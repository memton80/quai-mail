using QuaiMail.Core.Mail;
using QuaiMail.Core.Outbox;

namespace QuaiMail.Core.Tests.ViewModels;

/// <summary>Envoi programmé.</summary>
public sealed partial class OutboxTests
{
    private async Task<bool> ScheduleAsync(string subject, DateTimeOffset at)
    {
        await _composer.NewAsync(null);
        (_composer.To, _composer.Subject, _composer.Body) = ("lea@example.org", subject, "Texte");
        return await _composer.SendLaterAsync(at);
    }

    [Fact]
    public async Task A_scheduled_message_leaves_at_its_time_and_not_before()
    {
        var outbox = Outbox();
        Assert.False(await ScheduleAsync("Plus tard", _time.GetUtcNow()));
        Assert.Equal("Composer_ScheduledPast", _composer.ErrorMessage);
        Assert.True(_composer.IsOpen);

        Assert.True(await _composer.SendLaterAsync(_time.GetUtcNow().AddHours(10)));
        Assert.False(_composer.IsOpen);
        Assert.StartsWith("Composer_Scheduled(", _composer.SentMessage, StringComparison.Ordinal);
        Assert.Contains("Outbox_Scheduled(", Assert.Single(outbox.Items).Details, StringComparison.Ordinal);
        Assert.False(outbox.CanUndo);

        // Ni la connexion qui revient, ni la fermeture ne le font partir en avance.
        _time.Advance(TimeSpan.FromHours(9));
        await outbox.OnNetworkBackAsync();
        await outbox.FlushAsync();
        await outbox.ProcessAsync();
        Assert.Empty(_mail.Sent);

        // Quai Mail rouvert après l'heure : il part.
        _time.Advance(TimeSpan.FromHours(3));
        var reopened = Outbox();
        await reopened.ProcessAsync();
        Assert.Equal("Plus tard", Assert.Single(_mail.Sent).Subject);
        Assert.False(reopened.HasItems);
    }

    [Fact]
    public async Task A_scheduled_message_can_be_taken_back_or_sent_now()
    {
        var outbox = Outbox();
        await ScheduleAsync("Un", _time.GetUtcNow().AddDays(3));
        Assert.True(await outbox.EditAsync(outbox.Items[0]));
        Assert.Equal(("Un", true, false), (_composer.Subject, _composer.IsOpen, outbox.HasItems));

        await _composer.SendLaterAsync(_time.GetUtcNow().AddDays(3));
        await outbox.SendNowAsync(outbox.Items[0]);
        Assert.Equal("Un", Assert.Single(_mail.Sent).Subject);
    }

    [Fact]
    public async Task Closing_only_recalls_a_message_due_within_the_day()
    {
        var outbox = Outbox();
        await ScheduleAsync("Dans trois jours", _time.GetUtcNow().AddDays(3));
        Assert.True(await outbox.ConfirmCloseAsync());
        Assert.Empty(_dialogs.Confirmations);

        await ScheduleAsync("Demain matin", _time.GetUtcNow().AddHours(12));
        _dialogs.ConfirmAnswer = false;
        Assert.False(await outbox.ConfirmCloseAsync());
        Assert.Equal("Outbox_CloseScheduledTitle", _dialogs.Confirmations[^1].Title);

        // Un message coincé (serveur injoignable) passe avant.
        _mail.SendFailure = new MailConnectionException(MailError.HostNotFound, "smtp.example.org:465", "SMTP");
        _time.Advance(TimeSpan.FromHours(13));
        await outbox.ProcessAsync();
        await outbox.ConfirmCloseAsync();
        Assert.Equal(("Outbox_CloseTitle", "Outbox_CloseMessage(1)"), (_dialogs.Confirmations[^1].Title, _dialogs.Confirmations[^1].Message));
        Assert.Equal(OutboxReason.Offline, _store.List().Single(i => i.Subject == "Demain matin").Reason);
    }
}
