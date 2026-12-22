using QuaiMail.Core.Mail;

namespace QuaiMail.Core.Tests.ViewModels;

/// <summary>Ce qui a été lu, marqué, supprimé ou reçu ailleurs suit ici, sans rien déranger.</summary>
public sealed partial class MailViewModelsTests
{
    [Fact]
    public async Task A_background_synchronization_updates_counters_the_list_and_the_other_folders()
    {
        var (mailbox, account) = await OpenInboxAsync();
        _mail.Folders[account.Id].Add(new MailFolderInfo("Listes", "Listes", 0, FolderRole.None, true, 1, 3));
        _mail.Messages["Listes"] = [Header(1), Header(2), Header(3)];
        await mailbox.RefreshAsync();
        mailbox.SelectedItem = mailbox.Items.Single(i => i.Folder?.FullName == "Listes");
        await WaitForAsync(() => !mailbox.Messages.IsLoading && mailbox.Messages.Messages.Count == 3);
        mailbox.SelectedItem = mailbox.Items.Single(i => i.Role == FolderRole.Inbox);
        await WaitForAsync(() => !mailbox.Messages.IsLoading && mailbox.Messages.Messages.Count == 4);
        var lines = mailbox.Items.ToList();
        var row = mailbox.Messages.Messages.Single(m => m.Uid == 3);
        var busy = 0;
        mailbox.Messages.PropertyChanged += (_, e) => busy += e.PropertyName == "IsLoading" && mailbox.Messages.IsLoading ? 1 : 0;

        // Depuis le téléphone : le 3 de la boîte de réception lu, le 1 de « Listes » supprimé, son 2 marqué d'une étoile.
        _mail.Folders[account.Id] = [new MailFolderInfo("INBOX", "INBOX", 0, FolderRole.Inbox, true, 1, 4), new MailFolderInfo("Listes", "Listes", 0, FolderRole.None, true, 7, 9)];
        _mail.Messages["INBOX"][2] = Header(3) with { IsRead = true };
        _mail.Messages["Listes"] = [Header(2) with { IsFlagged = true }, Header(3)];
        await mailbox.SynchronizeAsync();

        // Mêmes lignes dans le volet (pas de clignotement), compteurs du serveur.
        Assert.Equal(lines, mailbox.Items);
        Assert.Equal(1, mailbox.Items.Single(i => i.Role == FolderRole.Inbox).Unread);
        Assert.Equal(1, mailbox.Items.Single(i => i.Folder?.FullName == "Listes").Unread);
        Assert.Equal(1, mailbox.InboxUnread);
        Assert.True(row.IsRead);
        Assert.Equal(0, busy);
        Assert.Equal([3u, 2u], _cache.GetMessages(account.Id, "Listes", 0, 10).Select(m => m.Uid));
        Assert.True(_cache.GetMessages(account.Id, "Listes", 0, 10)[1].IsFlagged);
    }

    [Fact]
    public async Task A_folder_created_elsewhere_appears_and_a_dead_server_changes_nothing()
    {
        var (mailbox, account) = await OpenInboxAsync();
        _mail.Folders[account.Id].Add(new MailFolderInfo("Nouveau", "Nouveau", 0, FolderRole.None, true, 0, 0));

        await mailbox.SynchronizeAsync();
        Assert.Contains(mailbox.Items, i => i.Folder?.FullName == "Nouveau");
        Assert.Equal(FolderRole.Inbox, mailbox.SelectedItem?.Role);

        _mail.Failure = new MailConnectionException(MailError.Timeout, "imap.example.org:993", "IMAP");
        await mailbox.SynchronizeAsync();
        Assert.Null(mailbox.ErrorMessage);
        Assert.False(mailbox.Messages.HasError);
        Assert.Equal(4, mailbox.Messages.Messages.Count);
    }

    [Fact]
    public async Task An_inbox_changed_elsewhere_follows_at_once_even_when_another_folder_is_shown()
    {
        var (mailbox, account) = await OpenInboxAsync();
        var inbox = mailbox.Items.Single(i => i.Role == FolderRole.Inbox);
        mailbox.Messages.SelectedMessage = mailbox.Messages.Messages.Single(m => m.Uid == 2);
        await WaitForAsync(() => mailbox.Reader.Content?.Uid == 2 && !mailbox.Reader.IsLoading);

        _mail.Messages["INBOX"] = [Header(1) with { IsRead = true }, Header(3) with { IsFlagged = true }, Header(4)];
        await mailbox.OnInboxChangedAsync(account);

        Assert.Equal([4u, 3u, 1u], mailbox.Messages.Messages.Select(m => m.Uid));
        Assert.True(mailbox.Messages.Messages[1].IsFlagged);
        Assert.True(mailbox.Messages.Messages[2].IsRead);
        Assert.Equal(1, inbox.Unread);
        Assert.False(mailbox.Reader.HasMessage);

        _mail.Folders[account.Id].Add(new MailFolderInfo("Envoyés", "Envoyés", 0, FolderRole.Sent, true, 0, 0));
        await mailbox.RefreshAsync();
        mailbox.SelectedItem = mailbox.Items.Single(i => i.Role == FolderRole.Sent);
        await WaitForAsync(() => !mailbox.Messages.IsLoading);
        _mail.Messages["INBOX"] = [Header(4)];
        await mailbox.OnInboxChangedAsync(account);
        Assert.Equal([4u], _cache.GetMessages(account.Id, "INBOX", 0, 10).Select(m => m.Uid));
        Assert.Equal(0, mailbox.Items.Single(i => i.Role == FolderRole.Inbox).Unread);
    }

    [Fact]
    public async Task Coming_back_to_the_window_synchronizes_only_if_it_has_been_a_while()
    {
        var (mailbox, _) = await OpenInboxAsync();
        var calls = _mail.Calls.Count;

        await mailbox.SynchronizeIfOlderThanAsync(TimeSpan.FromMinutes(1));
        Assert.Equal(calls, _mail.Calls.Count);

        await mailbox.SynchronizeIfOlderThanAsync(TimeSpan.Zero);
        Assert.True(_mail.Calls.Count > calls);
    }
}
