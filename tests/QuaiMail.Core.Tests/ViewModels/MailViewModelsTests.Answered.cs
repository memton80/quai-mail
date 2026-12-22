using QuaiMail.Core.Accounts;
using QuaiMail.Core.Drafts;
using QuaiMail.Core.Mail;
using QuaiMail.Core.Outbox;
using QuaiMail.Core.Storage;
using QuaiMail.Core.Tests.Support;
using QuaiMail.Core.ViewModels;

namespace QuaiMail.Core.Tests.ViewModels;

/// <summary>Marques « répondu » et « transféré ».</summary>
public sealed partial class MailViewModelsTests
{
    [Fact]
    public async Task A_reply_or_a_forward_marks_the_original_once_it_is_really_sent()
    {
        var (mailbox, account) = await OpenInboxAsync();
        var drafts = new DraftStore(_paths);
        var outbox = new OutboxStore(_paths);
        var composer = new ComposerViewModel(_accounts, drafts, _mail, _shell, _dialogs, Files, new KeyStrings(), outbox: outbox, settings: _settings);
        var queue = new OutboxViewModel(outbox, drafts, _accounts, _mail, composer, _dialogs, new KeyStrings());
        composer.OriginalAnswered += (_, mail) => mailbox.OnAnswered(mail);
        _settings.Update(s => s.UndoSendSeconds = 30);
        mailbox.Messages.SelectedMessage = mailbox.Messages.Messages[0];
        await WaitForAsync(() => mailbox.Reader.Content is not null && !mailbox.Reader.IsLoading);

        // Encore annulable, dans la boîte d'envoi : rien n'est marqué ; parti, si.
        await composer.ReplyAsync(mailbox.Reader.Content!, account, all: false, "INBOX");
        await composer.SendAsync();
        Assert.Empty(_mail.Answered);
        await queue.FlushAsync();
        Assert.Equal([("INBOX", 4u, false)], _mail.Answered);
        Assert.True(mailbox.Messages.Messages[0] is { IsAnswered: true, IsForwarded: false });
        Assert.True(_cache.GetMessages(account.Id, "INBOX", 0, 10)[0].IsAnswered);

        // Transfert, sans délai ; un message neuf ne marque rien.
        _settings.Update(s => s.UndoSendSeconds = 0);
        await composer.ForwardAsync(mailbox.Reader.Content!, account, "INBOX");
        composer.To = "lea@example.org";
        await composer.SendAsync();
        Assert.Equal(("INBOX", 4u, true), _mail.Answered[^1]);
        Assert.True(mailbox.Messages.Messages[0].IsForwarded);
        await composer.NewAsync(account.Id);
        (composer.To, composer.Subject) = ("lea@example.org", "Bonjour");
        await composer.SendAsync();
        Assert.Equal(2, _mail.Answered.Count);
        Assert.Equal(3, _mail.Sent.Count);
    }

    [Fact]
    public async Task Marks_set_by_another_program_follow_the_synchronization()
    {
        var (mailbox, account) = await OpenInboxAsync();
        _mail.Messages["INBOX"][3] = Header(4) with { IsAnswered = true, IsForwarded = true };

        await mailbox.OnInboxChangedAsync(account);

        Assert.True(mailbox.Messages.Messages[0] is { IsAnswered: true, IsForwarded: true });
        Assert.True(_cache.GetMessages(account.Id, "INBOX", 0, 1)[0] is { IsAnswered: true, IsForwarded: true });
    }
}
