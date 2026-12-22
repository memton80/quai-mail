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
}
