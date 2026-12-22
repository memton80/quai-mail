using QuaiMail.Core.Mail;

namespace QuaiMail.Core.Tests.Mail;

/// <summary>Dossiers particuliers d'un serveur qui n'annonce pas leur rôle (pas de SPECIAL-USE).</summary>
public sealed class SpecialFoldersTests
{
    [Theory]
    [InlineData("Sent", FolderRole.Sent)]
    [InlineData("Sent Items", FolderRole.Sent)]
    [InlineData("Éléments envoyés", FolderRole.Sent)]
    [InlineData("messages envoyes", FolderRole.Sent)]
    [InlineData("Trash", FolderRole.Trash)]
    [InlineData("Deleted Items", FolderRole.Trash)]
    [InlineData("CORBEILLE", FolderRole.Trash)]
    [InlineData("Brouillons", FolderRole.Drafts)]
    [InlineData("Junk E-mail", FolderRole.Junk)]
    [InlineData("Courrier indésirable", FolderRole.Junk)]
    [InlineData("Archives", FolderRole.Archive)]
    [InlineData("Clients", FolderRole.None)]
    [InlineData("Factures envoyées", FolderRole.None)]
    public void A_role_is_guessed_from_the_usual_names(string name, FolderRole role)
    {
        var folders = SpecialFolders.Complete([Folder("INBOX", FolderRole.Inbox), Folder(name)]);

        Assert.Equal(role, folders[1].Role);
    }

    [Fact]
    public void An_announced_role_wins_and_each_role_goes_to_one_folder_only()
    {
        var folders = SpecialFolders.Complete(
            [Folder("INBOX", FolderRole.Inbox), Folder("Corbeille", FolderRole.Trash), Folder("Trash"), Folder("Sent Messages"), Folder("Sent"), Folder("Archives") with { CanSelect = false }]);

        Assert.Equal([FolderRole.Inbox, FolderRole.Trash, FolderRole.None, FolderRole.None, FolderRole.Sent, FolderRole.None], folders.Select(f => f.Role));
    }

    [Fact]
    public void A_folder_of_the_user_deeper_in_the_tree_is_left_alone()
    {
        var folders = SpecialFolders.Complete(
            [Folder("INBOX", FolderRole.Inbox), Folder("Clients"), new MailFolderInfo("Clients/Corbeille", "Corbeille", 1, FolderRole.None, true, 0, 0)]);

        Assert.All(folders.Skip(1), f => Assert.Equal(FolderRole.None, f.Role));
    }

    [Fact]
    public void Folders_all_stored_under_the_inbox_get_their_role_and_come_back_to_the_top()
    {
        // Courier, Cyrus : tout est rangé sous INBOX, sans que l'espace de noms soit annoncé.
        var folders = SpecialFolders.Complete(
        [
            Folder("INBOX", FolderRole.Inbox),
            new MailFolderInfo("INBOX.Trash", "Trash", 1, FolderRole.None, true, 0, 0),
            new MailFolderInfo("INBOX.Sent", "Sent", 1, FolderRole.None, true, 0, 0),
            new MailFolderInfo("INBOX.Clients", "Clients", 1, FolderRole.None, true, 0, 0),
            new MailFolderInfo("INBOX.Clients.2026", "2026", 2, FolderRole.None, true, 0, 0),
        ]);

        Assert.Equal([(FolderRole.Inbox, 0), (FolderRole.Trash, 0), (FolderRole.Sent, 0), (FolderRole.None, 0), (FolderRole.None, 1)], folders.Select(f => (f.Role, f.Depth)));
        Assert.Equal(["INBOX", "INBOX.Sent", "INBOX.Trash", "INBOX.Clients", "INBOX.Clients.2026"], FolderOrder.Sort(folders).Select(f => f.FullName));
    }

    [Fact]
    public void Sub_folders_stay_just_under_their_special_parent()
    {
        var folders = FolderOrder.Sort(
        [
            Folder("Clients"), new MailFolderInfo("Archives/2026", "2026", 1, FolderRole.None, true, 0, 0), Folder("Archives", FolderRole.Archive),
            Folder("Archives perso"), Folder("INBOX", FolderRole.Inbox),
        ]);

        Assert.Equal(["INBOX", "Archives", "Archives/2026", "Archives perso", "Clients"], folders.Select(f => f.FullName));
    }

    private static MailFolderInfo Folder(string name, FolderRole role = FolderRole.None) => new(name, name, 0, role, true, 0, 0);
}
