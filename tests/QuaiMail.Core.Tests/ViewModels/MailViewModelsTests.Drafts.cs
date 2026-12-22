using QuaiMail.Core.Mail;

namespace QuaiMail.Core.Tests.ViewModels;

/// <summary>Dossier Brouillons du serveur vu de la liste et du volet de lecture.</summary>
public sealed partial class MailViewModelsTests
{
    [Fact]
    public async Task A_mail_of_the_drafts_folder_can_be_resumed_and_the_list_follows_when_it_closes()
    {
        var (mailbox, account) = await OpenInboxAsync();
        mailbox.Messages.SelectedMessage = mailbox.Messages.Messages[0];
        await WaitForAsync(() => !mailbox.Reader.IsLoading && mailbox.Reader.Content is not null);
        Assert.False(mailbox.Reader.IsDraft);

        _mail.Folders[account.Id].Add(new MailFolderInfo("Brouillons", "Brouillons", 0, FolderRole.Drafts, true, 0, 1));
        _mail.Messages["Brouillons"] = [Header(40)];
        await mailbox.RefreshAsync();
        mailbox.SelectedItem = mailbox.Items.Single(i => i.Role == FolderRole.Drafts);
        await WaitForAsync(() => !mailbox.Messages.IsLoading && mailbox.Messages.Messages.Count == 1);
        mailbox.Messages.SelectedMessage = mailbox.Messages.Messages[0];
        await WaitForAsync(() => !mailbox.Reader.IsLoading && mailbox.Reader.Content is not null);
        Assert.True(mailbox.Reader.IsDraft);

        // Repris puis envoyé : il a quitté le dossier du serveur, la liste et le volet de lecture suivent.
        _mail.Messages["Brouillons"] = [];
        await mailbox.OnMessageClosedAsync();
        Assert.Empty(mailbox.Messages.Messages);
        Assert.False(mailbox.Reader.HasMessage);
        Assert.False(mailbox.Reader.IsDraft);
    }
}
