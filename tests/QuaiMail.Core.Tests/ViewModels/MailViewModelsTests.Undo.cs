using QuaiMail.Core.Mail;

namespace QuaiMail.Core.Tests.ViewModels;

/// <summary>Annuler une suppression ou un déplacement.</summary>
public sealed partial class MailViewModelsTests
{
    private static MessageHeader Identified(uint uid) => Header(uid) with { MessageId = $"{uid}@example.org" };

    [Fact]
    public async Task A_deletion_or_a_move_can_be_undone()
    {
        var (mailbox, account) = await OpenInboxAsync();
        _mail.Folders[account.Id].AddRange([new MailFolderInfo("Corbeille", "Corbeille", 0, FolderRole.Trash, true, 0, 0), new MailFolderInfo("Archives", "Archives", 0, FolderRole.Archive, true, 0, 0)]);
        _mail.Messages["INBOX"] = [Identified(1), Identified(2), Identified(3), Identified(4)];
        await mailbox.RefreshAsync();
        Assert.False(mailbox.UndoMoveCommand.CanExecute(null));

        var rows = mailbox.Messages.Messages.ToList();
        Assert.Equal(2, await mailbox.DeleteAsync([rows[0], rows[1]]));
        Assert.Equal("Undo_MovedMany(2,Folder_Trash)", mailbox.MoveNotice);
        Assert.Equal(2, mailbox.Messages.Messages.Count);

        // Le serveur les a remis : ils reviennent dans la liste.
        await mailbox.UndoMoveAsync();
        Assert.Equal("back Corbeille>INBOX 4,3", _mail.Batches[^1]);
        Assert.Equal([4u, 3, 2, 1], mailbox.Messages.Messages.Select(m => m.Uid));
        Assert.False(mailbox.CanUndoMove);
        await mailbox.UndoMoveAsync();
        Assert.Single(_mail.Batches, b => b.StartsWith("back", StringComparison.Ordinal));

        // Seul le dernier déplacement s'annule ; le délai passé, plus rien.
        await mailbox.ArchiveAsync([mailbox.Messages.Messages[0]]);
        Assert.Equal("Undo_MovedOne(Folder_Archive)", mailbox.MoveNotice);
        mailbox.DismissUndo();
        Assert.False(mailbox.UndoMoveCommand.CanExecute(null));
    }

    [Fact]
    public async Task Mails_can_only_be_dropped_on_another_folder_of_their_account()
    {
        var (mailbox, account) = await OpenInboxAsync();
        var bob = AddAccount("bob@example.org");
        _mail.Folders[account.Id].AddRange([new MailFolderInfo("Projets", "Projets", 0, FolderRole.None, true, 0, 0), new MailFolderInfo("Boîte", "Boîte", 0, FolderRole.None, false, 0, 0)]);
        _mail.Folders[bob.Id] = [new MailFolderInfo("Projets", "Projets", 0, FolderRole.None, true, 0, 0)];
        await mailbox.RefreshAsync();
        var mails = mailbox.Messages.Messages.Take(2).ToList();
        bool Accepts(Func<QuaiMail.Core.ViewModels.NavItemViewModel, bool> line) => mailbox.CanDrop(mails, mailbox.Items.Single(line));

        Assert.True(Accepts(i => i.AccountId == account.Id && i.Folder?.FullName == "Projets"));
        Assert.False(Accepts(i => i.AccountId == account.Id && i.Folder?.FullName == "INBOX"));
        Assert.False(Accepts(i => i.AccountId == account.Id && i.Folder?.FullName == "Boîte"));
        Assert.False(Accepts(i => i.AccountId == account.Id && i.IsAccount));
        Assert.False(Accepts(i => i.AccountId == bob.Id && i.Folder?.FullName == "Projets"));
        Assert.False(Accepts(i => i.IsUnified));
        Assert.False(mailbox.CanDrop([], mailbox.Items.First(i => i.Folder?.FullName == "Projets")));
        Assert.False(mailbox.CanDrop(mails, null));
    }

    [Fact]
    public async Task What_cannot_be_put_back_is_said()
    {
        var (mailbox, account) = await OpenInboxAsync();
        _mail.Folders[account.Id].Add(new MailFolderInfo("Corbeille", "Corbeille", 0, FolderRole.Trash, true, 0, 0));
        _mail.Messages["INBOX"] = [Header(1), Identified(2), Identified(3)];
        await mailbox.RefreshAsync();

        // Un mail sans Message-Id ne se retrouverait pas : l'annulation n'est pas proposée.
        await mailbox.DeleteAsync(mailbox.Messages.Messages.Where(m => m.Uid != 3).ToList());
        Assert.False(mailbox.CanUndoMove);

        await mailbox.DeleteAsync(mailbox.Messages.Messages.Single());
        _mail.Lost.Add("3@example.org");
        await mailbox.UndoMoveAsync();
        Assert.Equal("Undo_Missing(1)", mailbox.ErrorMessage);
    }
}
