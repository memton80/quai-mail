using QuaiMail.Core.Mail;
using QuaiMail.Core.ViewModels;

namespace QuaiMail.Core.Tests.ViewModels;

/// <summary>Créer, renommer, supprimer et vider un dossier ; tout marquer lu.</summary>
public sealed partial class MailViewModelsTests
{
    private async Task<(MailboxViewModel Mailbox, string AccountId)> OpenWithFoldersAsync()
    {
        var (mailbox, account) = await OpenInboxAsync();
        _mail.Folders[account.Id].AddRange([
            new MailFolderInfo("Projets", "Projets", 0, FolderRole.None, true, 1, 2),
            new MailFolderInfo("Projets/Maison", "Maison", 1, FolderRole.None, true, 0, 1),
            new MailFolderInfo("Projets.vieux", "Projets.vieux", 0, FolderRole.None, true, 0, 0),
            new MailFolderInfo("Corbeille", "Corbeille", 0, FolderRole.Trash, true, 1, 2)]);
        _mail.Messages["Projets"] = [Header(11), Header(12)];
        _mail.Messages["Projets/Maison"] = [Header(21)];
        _mail.Messages["Corbeille"] = [Header(31), Header(32)];
        await mailbox.RefreshAsync();
        return (mailbox, account.Id);
    }

    private static NavItemViewModel FolderLine(MailboxViewModel mailbox, string path) => mailbox.Items.Single(i => i.Folder?.FullName == path);

    [Fact]
    public async Task Folders_are_created_at_the_root_or_inside_another()
    {
        var (mailbox, _) = await OpenWithFoldersAsync();
        _dialogs.Texts.Enqueue(null);
        _dialogs.Texts.Enqueue("  Factures ");
        _dialogs.Texts.Enqueue("2026");

        Assert.False(await mailbox.CreateFolderAsync(mailbox.Items[0]));
        Assert.True(await mailbox.CreateFolderAsync(mailbox.Items[0]));
        Assert.True(await mailbox.CreateFolderAsync(FolderLine(mailbox, "Factures")));

        Assert.Equal(["create >Factures", "create Factures>2026"], _mail.Calls.Where(c => c.StartsWith("create", StringComparison.Ordinal)));
        Assert.Equal(1, FolderLine(mailbox, "Factures/2026").Depth);
        Assert.Equal(["NewFolder_Title", "NewFolder_Title", "NewFolder_SubTitle(Factures)"], _dialogs.AskedTexts.Select(a => a.Title));
    }

    [Fact]
    public async Task Renaming_a_folder_keeps_it_shown_and_role_folders_cannot_be_changed()
    {
        var (mailbox, _) = await OpenWithFoldersAsync();
        mailbox.SelectedItem = FolderLine(mailbox, "Projets/Maison");
        await WaitForAsync(() => !mailbox.Messages.IsLoading && mailbox.Messages.Messages.Count == 1);
        _dialogs.Texts.Enqueue("Chantiers");

        Assert.True(await mailbox.RenameFolderAsync(FolderLine(mailbox, "Projets")));
        Assert.Equal(("RenameFolder_Title(Projets)", "Projets"), _dialogs.AskedTexts[^1]);
        Assert.Equal("Chantiers/Maison", mailbox.SelectedItem?.Folder?.FullName);
        await WaitForAsync(() => !mailbox.Messages.IsLoading && mailbox.Messages.FolderName == "Chantiers/Maison" && mailbox.Messages.Messages.Count == 1);

        Assert.All(new[] { "INBOX", "Corbeille" }, path => Assert.False(MailboxViewModel.CanChange(FolderLine(mailbox, path))));
        Assert.False(await mailbox.RenameFolderAsync(FolderLine(mailbox, "Corbeille")));
        Assert.False(await mailbox.DeleteFolderAsync(FolderLine(mailbox, "INBOX")));

        // Refusé par le serveur : dit, et rien ne change.
        _dialogs.Texts.Enqueue("a/b");
        _mail.Failure = new MailConnectionException(MailError.InvalidFolderName, "imap.example.org:993", "IMAP");
        Assert.False(await mailbox.RenameFolderAsync(FolderLine(mailbox, "Chantiers")));
        Assert.Contains("MailError_InvalidFolderName", mailbox.ErrorMessage, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Deleting_a_folder_moves_its_mails_to_the_trash_first()
    {
        var (mailbox, _) = await OpenWithFoldersAsync();
        Assert.False(await mailbox.DeleteFolderAsync(FolderLine(mailbox, "Projets")));
        Assert.Equal(["DeleteFolder_Title(Projets)"], _dialogs.Errors);
        Assert.Empty(_mail.Moves);

        _dialogs.ConfirmAnswer = false;
        Assert.False(await mailbox.DeleteFolderAsync(FolderLine(mailbox, "Projets/Maison")));
        Assert.Equal(("DeleteFolder_Title(Maison)", "DeleteFolder_Message(1)", true), _dialogs.Confirmations[^1]);
        Assert.Empty(_mail.Moves);

        _dialogs.ConfirmAnswer = true;
        mailbox.SelectedItem = FolderLine(mailbox, "Projets/Maison");
        Assert.True(await mailbox.DeleteFolderAsync(FolderLine(mailbox, "Projets/Maison")));
        Assert.Equal([(21u, "Projets/Maison", "Corbeille")], _mail.Moves);
        Assert.Equal(FolderRole.Inbox, mailbox.SelectedItem?.Role);
        Assert.DoesNotContain(mailbox.Items, i => i.Folder?.FullName == "Projets/Maison");

        // Vide : la question le dit. « Projets.vieux » n'est pas un sous-dossier de « Projets ».
        Assert.True(await mailbox.DeleteFolderAsync(FolderLine(mailbox, "Projets.vieux")));
        Assert.Equal("DeleteFolder_Empty", _dialogs.Confirmations[^1].Message);
        Assert.True(await mailbox.DeleteFolderAsync(FolderLine(mailbox, "Projets")));
        Assert.Empty(_mail.PermanentlyDeleted);
    }

    [Fact]
    public async Task Everything_is_marked_read_even_what_is_not_shown()
    {
        var (mailbox, accountId) = await OpenWithFoldersAsync();
        var bob = AddAccount("bob@example.org");
        _mail.Folders[bob.Id] = [new MailFolderInfo("INBOX", "INBOX", 0, FolderRole.Inbox, true, 2, 4)];
        _cache.SaveMessages(accountId, "Projets", 1, [Header(11), Header(12)]);
        await mailbox.RefreshAsync();
        mailbox.Messages.SelectedMessage = mailbox.Messages.Messages.First(m => !m.IsRead);
        await WaitForAsync(() => mailbox.Reader.Content is not null && !mailbox.Reader.IsLoading);

        // Un dossier qui n'est pas affiché : le serveur, le cache et le compteur suivent.
        Assert.Equal(1, await mailbox.MarkAllReadAsync(FolderLine(mailbox, "Projets")));
        Assert.Equal("flags Projets 11", _mail.Batches[^1]);
        Assert.All(_cache.GetMessages(accountId, "Projets", 0, 10), m => Assert.True(m.IsRead));
        Assert.Equal(0, FolderLine(mailbox, "Projets").Unread);

        // La boîte unifiée : la boîte de réception de chaque compte.
        Assert.Equal(4, await mailbox.MarkAllReadAsync(mailbox.Items.Single(i => i.IsUnified)));
        Assert.Equal(["flags INBOX 1,3", "flags INBOX 1,3"], _mail.Batches[^2..]);
        Assert.All(mailbox.Messages.Messages, m => Assert.True(m.IsRead));
        Assert.True(mailbox.Reader.IsRead);
        Assert.Equal(0, mailbox.InboxUnread);
        Assert.Equal(0, await mailbox.MarkAllReadAsync(mailbox.Items.First(i => i.IsAccount)));
    }

    [Fact]
    public async Task Emptying_the_trash_asks_first_and_only_touches_the_counted_mails()
    {
        var (mailbox, accountId) = await OpenWithFoldersAsync();
        var trash = FolderLine(mailbox, "Corbeille");
        mailbox.SelectedItem = trash;
        await WaitForAsync(() => !mailbox.Messages.IsLoading && mailbox.Messages.Messages.Count == 2);
        mailbox.Messages.SelectedMessage = mailbox.Messages.Messages[0];
        await WaitForAsync(() => mailbox.Reader.Content is not null && !mailbox.Reader.IsLoading);

        _dialogs.ConfirmAnswer = false;
        Assert.Equal(0, await mailbox.EmptyFolderAsync(trash));
        Assert.Equal(("EmptyFolder_Title(Folder_Trash)", "EmptyFolder_Message(2)", true), _dialogs.Confirmations[^1]);
        Assert.Empty(_mail.PermanentlyDeleted);

        _dialogs.ConfirmAnswer = true;
        var emptying = mailbox.EmptyFolderAsync(trash);
        Assert.Equal(2, await emptying);
        Assert.Equal([("Corbeille", 31u), ("Corbeille", 32u)], _mail.PermanentlyDeleted);
        Assert.False(mailbox.Reader.HasMessage);

        // Pas la boîte de réception, ni un dossier ordinaire.
        Assert.All(new[] { "INBOX", "Projets" }, path => Assert.False(MailboxViewModel.CanEmpty(FolderLine(mailbox, path))));
        Assert.Equal(0, await mailbox.EmptyFolderAsync(FolderLine(mailbox, "Projets")));

        // Déjà vide : aucune question.
        _mail.Messages["Corbeille"].Clear();
        var asked = _dialogs.Confirmations.Count;
        Assert.Equal(0, await mailbox.EmptyFolderAsync(FolderLine(mailbox, "Corbeille")));
        Assert.Equal(asked, _dialogs.Confirmations.Count);
        Assert.Empty(_cache.GetMessages(accountId, "Corbeille", 0, 10));
    }

    [Fact]
    public async Task Without_a_trash_the_question_says_the_mails_are_deleted_for_good()
    {
        var (mailbox, accountId) = await OpenWithFoldersAsync();
        _mail.Trash = null;
        _mail.Folders[accountId].RemoveAll(f => f.Role == FolderRole.Trash);
        await mailbox.RefreshAsync();

        Assert.True(await mailbox.DeleteFolderAsync(FolderLine(mailbox, "Projets/Maison")));

        Assert.Equal("DeleteFolder_Forever(1)", _dialogs.Confirmations[^1].Message);
        Assert.Equal([("Projets/Maison", 21u)], _mail.PermanentlyDeleted);
    }
}
