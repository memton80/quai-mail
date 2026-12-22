using QuaiMail.Core.Mail;
using QuaiMail.Core.ViewModels;

namespace QuaiMail.Core.Tests.ViewModels;

/// <summary>Liste groupée par conversation, dans la boîte de réception.</summary>
public sealed partial class MailViewModelsTests
{
    [Fact]
    public async Task Grouping_is_a_choice_kept_in_the_settings_that_never_hides_a_search_result()
    {
        var account = AddAccount("alice@example.org");
        var folder = new MailFolderInfo("INBOX", "INBOX", 0, FolderRole.Inbox, true, 0, 0);
        _cache.SaveFolders(account.Id, [folder]);
        _mail.Messages["INBOX"] = [Identified(1), Identified(2), Identified(3) with { Thread = "1@example.org" }, Identified(4)];
        MessageListViewModel List() => new(_mail, _cache, new Support.KeyStrings(), new FixedTime(Now), settings: _settings);
        var list = List();
        await list.ShowAsync(account, folder, "Boîte");
        Assert.Same(list.Messages, list.Rows);

        list.SelectedMessage = list.Messages.Single(m => m.Uid == 1);
        list.IsGrouped = true;
        Assert.Equal([4u, 3, 1, 2], list.Rows.Select(m => m.Uid));
        Assert.Equal(1u, list.SelectedMessage?.Uid);
        list.ToggleConversation(list.Rows[1]);
        Assert.Equal([4u, 3, 2], list.Rows.Select(m => m.Uid));

        // Repliée, une conversation compte pour tous ses mails ; dépliée, chacun pour soi.
        Assert.Equal([3u, 1], list.TargetsOf(list.Rows[1]).Select(m => m.Uid));
        list.ToggleConversation(list.Rows[1]);
        Assert.Equal([3u], list.TargetsOf(list.Rows[1]).Select(m => m.Uid));

        // Retrouvé au prochain lancement ; jamais dans une recherche.
        var again = List();
        Assert.True(again.IsGrouped);
        await again.ShowAsync(account, folder, "Boîte");
        Assert.Equal(3, again.Rows.Count);
        await again.SearchAsync("Objet");
        Assert.Same(again.Messages, again.Rows);
        Assert.Equal(4, again.Rows.Count);
        await again.EndSearchAsync();
        Assert.Equal(3, again.Rows.Count);
        again.IsGrouped = false;
        Assert.False(_settings.Current.GroupConversations);
    }
}
