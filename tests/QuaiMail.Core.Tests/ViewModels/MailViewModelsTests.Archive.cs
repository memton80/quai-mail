using QuaiMail.Core.Mail;

namespace QuaiMail.Core.Tests.ViewModels;

/// <summary>Archiver, Indésirable, et retour en boîte de réception.</summary>
public sealed partial class MailViewModelsTests
{
    [Fact]
    public async Task Archive_and_junk_move_a_selection_and_not_junk_brings_it_back()
    {
        var (mailbox, account) = await OpenInboxAsync();
        _mail.Folders[account.Id].AddRange([new MailFolderInfo("Archives", "Archives", 0, FolderRole.Archive, true, 0, 0), new MailFolderInfo("Spam", "Spam", 0, FolderRole.Junk, true, 0, 0)]);
        await mailbox.RefreshAsync();
        var rows = mailbox.Messages.Messages.ToList();
        mailbox.Messages.SelectedMessage = rows[0];
        await WaitForAsync(() => mailbox.Reader.Content?.Uid == 4 && !mailbox.Reader.IsLoading);
        Assert.False(mailbox.Reader.IsJunk);

        Assert.Equal(2, await mailbox.ArchiveAsync([rows[0], rows[1]]));
        Assert.Equal("move INBOX 4,3", _mail.Batches[^1]);
        Assert.Equal([(4u, "INBOX", "Archives"), (3u, "INBOX", "Archives")], _mail.Moves);
        Assert.False(mailbox.Reader.HasMessage);

        Assert.Equal(1, await mailbox.MarkJunkAsync([rows[2]]));
        Assert.Equal((2u, "INBOX", "Spam"), _mail.Moves[^1]);
        Assert.Empty(_dialogs.Confirmations);

        _mail.Messages["Spam"] = [Header(9)];
        mailbox.SelectedItem = mailbox.Items.Single(i => i.Role == FolderRole.Junk);
        await WaitForAsync(() => !mailbox.Messages.IsLoading && mailbox.Messages.Messages.Count == 1);
        var junk = mailbox.Messages.Messages[0];
        Assert.True(mailbox.IsJunk(junk));
        mailbox.Messages.SelectedMessage = junk;
        await WaitForAsync(() => mailbox.Reader.IsJunk && !mailbox.Reader.IsLoading);
        Assert.Equal(1, await mailbox.NotJunkAsync([junk]));
        Assert.Equal((9u, "Spam", "INBOX"), _mail.Moves[^1]);
    }

    [Fact]
    public async Task A_missing_archive_folder_is_only_created_with_consent()
    {
        var (mailbox, account) = await OpenInboxAsync();
        _dialogs.ConfirmAnswer = false;
        Assert.Equal(0, await mailbox.ArchiveAsync([mailbox.Messages.Messages[0]]));
        Assert.Equal("CreateFolder_Title(Folder_Archive)", Assert.Single(_dialogs.Confirmations).Title);
        Assert.Empty(_mail.Moves);
        Assert.Equal(4, mailbox.Messages.Messages.Count);

        _dialogs.ConfirmAnswer = true;
        Assert.Equal(1, await mailbox.ArchiveAsync([mailbox.Messages.Messages[0]]));
        Assert.Contains("create >Folder_Archive", _mail.Calls);
        Assert.Equal((4u, "INBOX", "Folder_Archive"), Assert.Single(_mail.Moves));
        Assert.Contains(mailbox.Items, i => i.Role == FolderRole.Archive);

        // Serveur injoignable au moment de créer le dossier : dit, et rien ne bouge.
        _mail.Failure = new MailConnectionException(MailError.Timeout, "imap.example.org:993", "IMAP");
        Assert.Equal(0, await mailbox.MarkJunkAsync([mailbox.Messages.Messages[0]]));
        Assert.True(mailbox.HasError);
        Assert.NotNull(_cache.GetFolders(account.Id));
    }
}
