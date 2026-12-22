using QuaiMail.Core.Mail;
using QuaiMail.Core.Safety;
using QuaiMail.Core.Tests.Support;
using QuaiMail.Core.ViewModels;

namespace QuaiMail.Core.Tests.ViewModels;

/// <summary>Bloquer un expéditeur.</summary>
public sealed partial class MailViewModelsTests
{
    private static MessageHeader FromSpammer(uint uid) => new(uid, "Gagnez !", "Loterie", "Loterie@Spam.example", Now, false, false, 1000);

    private MailboxViewModel MailboxWith(BlockedSenders blocked) =>
        new(_accounts, _credentials, _mail, _cache, _shell, new MessageListViewModel(_mail, _cache, new KeyStrings(), new FixedTime(Now)), Reader(), _dialogs, new KeyStrings(), settings: _settings, blocked: blocked, trusted: Trusted);

    [Fact]
    public async Task A_blocked_sender_goes_to_junk_now_and_later_without_a_notification()
    {
        var account = AddAccount("alice@example.org");
        _mail.Folders[account.Id] = [new MailFolderInfo("INBOX", "INBOX", 0, FolderRole.Inbox, true, 3, 3), new MailFolderInfo("Spam", "Spam", 0, FolderRole.Junk, true, 0, 0)];
        _mail.Messages["INBOX"] = [Header(1), FromSpammer(2), FromSpammer(3), Header(5) with { FromAddress = "alice@example.org" }];
        var blocked = new BlockedSenders(_paths);
        var mailbox = MailboxWith(blocked);
        await mailbox.LoadAsync();
        await WaitForAsync(() => !mailbox.Messages.IsLoading && mailbox.Messages.Messages.Count == 4);
        MessageItemViewModel Row(uint uid) => mailbox.Messages.Messages.First(m => m.Uid == uid);
        Trusted.TrustAddress("loterie@spam.example");

        // Une seule adresse à la fois, et jamais la sienne.
        Assert.False(mailbox.CanBlock([Row(1), Row(2)]));
        Assert.False(mailbox.CanBlock([Row(5)]));
        Assert.False(mailbox.CanBlock([]));
        _dialogs.ConfirmAnswer = false;
        Assert.False(await mailbox.BlockSenderAsync([Row(2), Row(3)]));
        Assert.True(blocked.IsEmpty);

        _dialogs.ConfirmAnswer = true;
        Assert.True(await mailbox.BlockSenderAsync([Row(2), Row(3)]));
        Assert.Equal("Block_Title(loterie@spam.example)", _dialogs.Confirmations[^1].Title);
        Assert.Equal([(2u, "INBOX", "Spam"), (3u, "INBOX", "Spam")], _mail.Moves);
        Assert.Empty(Trusted.Addresses);
        Assert.True(new BlockedSenders(_paths).IsBlocked("LOTERIE@spam.example"));

        // Le suivant : rangé dès son arrivée, ni montré, ni compté, ni annoncé ; les autres mails, si.
        var unread = mailbox.InboxUnread;
        var announced = await mailbox.ReceiveAsync(account, [Header(7), FromSpammer(6)]);
        Assert.Equal([7u], announced.Select(m => m.Uid));
        Assert.Equal((6u, "INBOX", "Spam"), _mail.Moves[^1]);
        Assert.DoesNotContain(mailbox.Messages.Messages, m => m.Uid == 6);
        Assert.Equal(unread + 1, mailbox.InboxUnread);

        // Débloqué dans les Réglages.
        var list = new BlockedSendersViewModel(blocked, new KeyStrings());
        list.Remove(Assert.Single(list.Items));
        Assert.False(list.HasItems);
        Assert.Single(await mailbox.ReceiveAsync(account, [FromSpammer(8)]));
    }

    [Fact]
    public async Task Without_a_junk_folder_or_a_connection_a_blocked_mail_is_never_lost()
    {
        var account = AddAccount("alice@example.org");
        _mail.Folders[account.Id] = [new MailFolderInfo("INBOX", "INBOX", 0, FolderRole.Inbox, true, 0, 0)];
        var blocked = new BlockedSenders(_paths);
        blocked.Block("loterie@spam.example");
        var mailbox = MailboxWith(blocked);
        await mailbox.LoadAsync();
        await WaitForAsync(() => !mailbox.Messages.IsLoading);

        // Pas d'indésirables : il reste, marqué lu, donc sans notification.
        Assert.Empty(await mailbox.ReceiveAsync(account, [FromSpammer(6)]));
        Assert.True(mailbox.Messages.Messages.Single().IsRead);
        Assert.Equal("flags INBOX 6", _mail.Batches[^1]);

        _mail.Folders[account.Id].Add(new MailFolderInfo("Spam", "Spam", 0, FolderRole.Junk, true, 0, 0));
        await mailbox.RefreshAsync();
        _mail.FailingFolder = "INBOX";
        Assert.Equal([9u], (await mailbox.ReceiveAsync(account, [FromSpammer(9)])).Select(m => m.Uid));
    }
}
