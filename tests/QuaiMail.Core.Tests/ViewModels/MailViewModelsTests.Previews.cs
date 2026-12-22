using QuaiMail.Core.Mail;
using QuaiMail.Core.ViewModels;

namespace QuaiMail.Core.Tests.ViewModels;

/// <summary>Trombone et aperçu, lus après la liste.</summary>
public sealed partial class MailViewModelsTests
{
    [Fact]
    public async Task Previews_and_paperclips_complete_the_list_once_and_survive_a_refresh()
    {
        var account = AddAccount("alice@example.org");
        var folder = new MailFolderInfo("INBOX", "INBOX", 0, FolderRole.Inbox, true, 2, 4);
        _mail.Messages["INBOX"] = [Header(1), Header(2), Header(3), Header(4)];
        _mail.WithoutText.Add(1);
        var list = new MessageListViewModel(_mail, _cache, new Support.KeyStrings(), new FixedTime(Now), settings: _settings);

        await list.ShowAsync(account, folder, "Boîte");
        await list.Details;
        Assert.Equal(["Aperçu 4", "Aperçu 3", "Aperçu 2", ""], list.Messages.Select(m => m.Preview));
        Assert.Equal([true, true, true, false], list.Messages.Select(m => m.HasPreview));
        Assert.Equal([3u], list.Messages.Where(m => m.HasAttachments).Select(m => m.Uid));
        Assert.Equal(["INBOX 4,3,2,1"], _mail.DetailCalls);

        // Actualiser, ou rouvrir le dossier : gardés, sans rien redemander ; un nouveau mail est complété.
        _mail.Messages["INBOX"].Add(Header(5));
        await list.RefreshAsync();
        await list.Details;
        await list.ShowAsync(account, folder, "Boîte");
        await list.Details;
        Assert.Equal(["Aperçu 5", "Aperçu 4", "Aperçu 3", "Aperçu 2", ""], list.Messages.Select(m => m.Preview));
        Assert.Equal(["INBOX 4,3,2,1", "INBOX 5"], _mail.DetailCalls);

        // Sans connexion, le cache les montre ; coupés dans les Réglages, ils disparaissent tout de suite.
        _mail.Failure = new MailConnectionException(MailError.Timeout, "imap.example.org:993", "IMAP");
        await list.ShowAsync(account, folder, "Boîte");
        Assert.True(list.Messages[0].HasPreview);
        _settings.Update(s => s.ShowPreviews = false);
        Assert.All(list.Messages, m => Assert.False(m.HasPreview));
        _settings.Update(s => s.ShowPreviews = true);
        Assert.True(list.Messages[0].HasPreview);
    }

    [Fact]
    public async Task Previews_come_back_after_the_cache_is_emptied()
    {
        var account = AddAccount("alice@example.org");
        _mail.Folders[account.Id] = [new MailFolderInfo("INBOX", "INBOX", 0, FolderRole.Inbox, true, 2, 4), new MailFolderInfo("Autre", "Autre", 0, FolderRole.None, true, 0, 0)];
        _mail.Messages["INBOX"] = [Header(1), Header(2), Header(3), Header(4)];
        var list = new MessageListViewModel(_mail, _cache, new Support.KeyStrings(), new FixedTime(Now), settings: _settings);
        var mailbox = new MailboxViewModel(_accounts, _credentials, _mail, _cache, _shell, list, Reader(), _dialogs, new Support.KeyStrings(), settings: _settings);
        await mailbox.LoadAsync();
        await WaitForAsync(() => list.Messages.Count == 4 && list.Messages.All(m => m.Preview.Length > 0));

        // Cache vidé pendant qu'un autre dossier est affiché, puis retour à la boîte de réception.
        mailbox.SelectedItem = mailbox.Items.First(i => i.Folder?.FullName == "Autre");
        await WaitForAsync(() => !mailbox.Messages.IsLoading && mailbox.Messages.FolderName == "Autre");
        await mailbox.ClearCacheAsync();
        mailbox.SelectedItem = mailbox.Items.First(i => i.Folder?.FullName == "INBOX");
        await WaitForAsync(() => !mailbox.Messages.IsLoading && mailbox.Messages.Messages.Count == 4);
        await WaitForAsync(() => mailbox.Messages.Messages.All(m => m.Preview.Length > 0));
        Assert.Equal(["Aperçu 4", "Aperçu 3", "Aperçu 2", "Aperçu 1"], mailbox.Messages.Messages.Select(m => m.Preview));
    }

    [Fact]
    public async Task The_unified_inbox_shows_the_previews_of_every_account()
    {
        var first = AddAccount("alice@example.org");
        var second = AddAccount("bob@example.org");
        foreach (var account in new[] { first, second })
        {
            _mail.Folders[account.Id] = [new MailFolderInfo("INBOX", "INBOX", 0, FolderRole.Inbox, true, 2, 4)];
        }

        _mail.Messages["INBOX"] = [Header(1), Header(2), Header(3), Header(4)];
        var list = new MessageListViewModel(_mail, _cache, new Support.KeyStrings(), new FixedTime(Now), settings: _settings);

        // Le premier compte est déjà en cache avec ses aperçus ; le deuxième vient d'être ajouté.
        await list.ShowAsync(first, _mail.Folders[first.Id][0], "Boîte");
        await list.Details;
        await list.ShowUnifiedAsync([first, second], "Toutes");
        await list.Details;

        Assert.Equal(8, list.Messages.Count);
        Assert.All(list.Messages, m => Assert.StartsWith("Aperçu", m.Preview, StringComparison.Ordinal));
    }

    [Fact]
    public async Task Older_mails_keep_their_previews_when_their_folder_is_opened_again()
    {
        var account = AddAccount("alice@example.org");
        var inbox = new MailFolderInfo("INBOX", "INBOX", 0, FolderRole.Inbox, true, 0, 60);
        _mail.Messages["INBOX"] = [.. Enumerable.Range(1, 60).Select(uid => Header((uint)uid))];
        _mail.Messages["Autre"] = [];
        var list = new MessageListViewModel(_mail, _cache, new Support.KeyStrings(), new FixedTime(Now), settings: _settings);

        async Task OpenAndLoadOlderAsync()
        {
            await list.ShowAsync(account, inbox, "Boîte");
            await list.Details;
            await list.LoadMoreCommand.ExecuteAsync(null);
            await list.Details;
        }

        await OpenAndLoadOlderAsync();
        Assert.Equal(60, list.Messages.Count(m => m.Preview.Length > 0));
        var asked = _mail.DetailCalls.Count;

        await list.ShowAsync(account, new MailFolderInfo("Autre", "Autre", 0, FolderRole.None, true, 0, 0), "Autre");
        await OpenAndLoadOlderAsync();

        // Toujours là, sans les redemander au serveur.
        Assert.Equal(60, list.Messages.Count(m => m.Preview.Length > 0));
        Assert.Equal(asked, _mail.DetailCalls.Count);
    }
}
