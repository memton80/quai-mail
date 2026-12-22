using QuaiMail.Core.Mail;

namespace QuaiMail.Core.Tests.ViewModels;

/// <summary>Mail ouvert dans sa propre fenêtre : un second view-model de lecture.</summary>
public sealed partial class MailViewModelsTests
{
    [Fact]
    public async Task A_mail_in_its_own_window_follows_the_list_and_the_list_follows_it()
    {
        var (mailbox, account) = await OpenInboxAsync();
        var window = Reader();
        mailbox.Follow(window);
        var row = mailbox.Messages.Messages.First(m => m.Uid == 3);
        var unread = mailbox.InboxUnread;

        // Ouvert : lu dans la liste aussi, sans toucher au mail choisi.
        await window.ShowAsync(account, "INBOX", row.Header);
        Assert.True(row.IsRead);
        Assert.Equal(unread - 1, mailbox.InboxUnread);
        Assert.False(mailbox.Reader.HasMessage);
        Assert.Same(row, mailbox.RowOf(window));

        // Étoile posée dans la liste, puis retirée dans la fenêtre ; le même mail ouvert dans le volet suit.
        await mailbox.SetFlaggedAsync([row], flagged: true);
        Assert.True(window.IsFlagged);
        mailbox.Messages.SelectedMessage = row;
        await WaitForAsync(() => mailbox.Reader.Content?.Uid == 3 && !mailbox.Reader.IsLoading);
        await window.ToggleFlagAsync();
        Assert.False(row.IsFlagged);
        Assert.False(mailbox.Reader.IsFlagged);

        // Autre dossier affiché : la fenêtre sait encore agir sur son mail ; supprimé, elle est prévenue.
        _mail.Folders[account.Id].AddRange([new MailFolderInfo("Envoyés", "Envoyés", 0, FolderRole.Sent, true, 0, 0), new MailFolderInfo("Corbeille", "Corbeille", 0, FolderRole.Trash, true, 0, 0)]);
        await mailbox.RefreshAsync();
        mailbox.SelectedItem = mailbox.Items.Single(i => i.Role == FolderRole.Sent);
        await WaitForAsync(() => !mailbox.Messages.IsLoading && mailbox.Messages.FolderName == "Envoyés");
        var gone = new List<(string, uint)>();
        mailbox.MessagesGone += (_, items) => gone.AddRange(items.Select(i => (i.Folder, i.Uid)));
        Assert.True(await mailbox.DeleteAsync(mailbox.RowOf(window)!));
        Assert.Equal([("INBOX", 3u)], gone);

        mailbox.Unfollow(window);
        window.Detach();
        Assert.False(window.HasMessage);
        Assert.Null(mailbox.RowOf(window));
    }
}
