using QuaiMail.Core.Mail;

namespace QuaiMail.Core.Tests.ViewModels;

/// <summary>Clic sur une notification : le bon mail, ou marqué lu sans rien ouvrir.</summary>
public sealed partial class MailViewModelsTests
{
    [Fact]
    public void Notification_arguments_survive_windows_and_are_checked()
    {
        const string id = "0123456789abcdef0123456789abcdef";
        var one = new NotificationActivation(id, [7], NotificationAction.Reply);
        var back = NotificationActivation.From(one.ToArguments())!;
        Assert.Equal((id, 7u, NotificationAction.Reply), (back.AccountId, back.Uid, back.Action));

        var several = NotificationActivation.From(new NotificationActivation(id, [9, 8]).ToArguments())!;
        Assert.Equal([9u, 8u], several.Uids);
        Assert.Null(several.Uid);
        Assert.Equal(NotificationAction.Open, several.Action);

        Assert.Null(NotificationActivation.From(null));
        Assert.Null(NotificationActivation.From(new Dictionary<string, string> { ["account"] = "../..", ["uids"] = "7" }));
        var odd = NotificationActivation.From(new Dictionary<string, string> { ["account"] = id, ["uids"] = "x,-1,0,5", ["action"] = "42" })!;
        Assert.Equal([5u], odd.Uids);
        Assert.Equal(NotificationAction.Open, odd.Action);
    }

    [Fact]
    public async Task A_notification_opens_its_mail_from_any_folder_even_behind_a_filter_or_a_draft()
    {
        var (mailbox, account) = await OpenInboxAsync();
        _mail.Folders[account.Id].Add(new MailFolderInfo("Envoyés", "Envoyés", 0, FolderRole.Sent, true, 0, 0));
        await mailbox.RefreshAsync();
        mailbox.SelectedItem = mailbox.Items.Single(i => i.Role == FolderRole.Sent);
        await WaitForAsync(() => !mailbox.Messages.IsLoading);

        Assert.True(await mailbox.OpenMessageAsync(account.Id, "INBOX", 3));
        Assert.Equal((FolderRole.Inbox, 3u), (mailbox.SelectedItem!.Role, mailbox.Reader.Content!.Uid));

        // Arrivé entre-temps, caché par un filtre, et un message en cours d'écriture : il se montre quand même.
        await mailbox.Messages.ApplyFilterAsync(ReadFilter.Read);
        _mail.Messages["INBOX"].Add(Header(5));
        _shell.OpenDraft(new QuaiMail.Core.Drafts.Draft { Body = "En cours" });
        Assert.True(await mailbox.OpenMessageAsync(account.Id, "INBOX", 5));
        Assert.Equal(5u, mailbox.Reader.Content!.Uid);
        Assert.True(_shell.IsDraftSetAside);
        _shell.ResumeDraft();
        Assert.True(await mailbox.OpenMessageAsync(account.Id, "INBOX", 5));
        Assert.True(_shell.IsDraftSetAside);

        // Supprimé depuis un autre appareil : la boîte de réception, sans mail inventé. Compte inconnu : rien.
        Assert.False(await mailbox.OpenMessageAsync(account.Id, "INBOX", 99));
        Assert.Equal(FolderRole.Inbox, mailbox.SelectedItem!.Role);
        Assert.False(await mailbox.OpenMessageAsync("inconnu", "INBOX", 1));
    }

    [Fact]
    public async Task Marking_read_from_a_notification_works_whatever_is_shown()
    {
        var (mailbox, account) = await OpenInboxAsync();
        var inbox = mailbox.Items.Single(i => i.Role == FolderRole.Inbox);
        await mailbox.MarkReadAsync(account.Id, "INBOX", [3]);
        Assert.True(mailbox.Messages.Messages.Single(m => m.Uid == 3).IsRead);
        Assert.False(mailbox.Reader.HasMessage);
        Assert.Equal(1, inbox.Unread);

        _mail.Folders[account.Id].Add(new MailFolderInfo("Envoyés", "Envoyés", 0, FolderRole.Sent, true, 0, 0));
        await mailbox.RefreshAsync();
        mailbox.SelectedItem = mailbox.Items.Single(i => i.Role == FolderRole.Sent);
        await WaitForAsync(() => !mailbox.Messages.IsLoading);
        _mail.Messages["INBOX"] = [.. _mail.Messages["INBOX"].Select(m => m with { IsRead = true })];
        await mailbox.MarkReadAsync(account.Id, "INBOX", [1]);
        Assert.Contains("flags INBOX 1", _mail.Batches);
        Assert.Equal(0, mailbox.Items.Single(i => i.Role == FolderRole.Inbox).Unread);
        Assert.All(_cache.GetMessages(account.Id, "INBOX", 0, 10), m => Assert.True(m.IsRead));
    }
}
