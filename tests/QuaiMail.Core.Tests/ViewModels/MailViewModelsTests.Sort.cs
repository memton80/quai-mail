using QuaiMail.Core.Mail;
using QuaiMail.Core.ViewModels;

namespace QuaiMail.Core.Tests.ViewModels;

/// <summary>Ordre de la liste des mails.</summary>
public sealed partial class MailViewModelsTests
{
    private static MessageHeader From(uint uid, string name, long size = 1000) =>
        new(uid, $"Objet {uid}", name, $"{uid}@example.org", Now.AddHours(uid), true, false, size);

    [Fact]
    public async Task The_chosen_order_is_kept_and_new_mails_find_their_place()
    {
        var account = AddAccount("alice@example.org");
        var folder = new MailFolderInfo("INBOX", "INBOX", 0, FolderRole.Inbox, true, 0, 0);
        _mail.Messages["INBOX"] = [From(1, "Zoé"), From(2, "Bob"), From(3, "Élodie")];
        MessageListViewModel List() => new(_mail, _cache, new Support.KeyStrings(), new FixedTime(Now), settings: _settings);
        var list = List();
        await list.ShowAsync(account, folder, "Boîte");
        Assert.Equal([3u, 2, 1], list.Messages.Select(m => m.Uid));
        Assert.Equal("Filter_All", list.FilterLabel);
        list.SelectedMessage = list.Messages[0];

        await list.ChangeSortCommand.ExecuteAsync("Sender");
        Assert.Equal([2u, 3, 1], list.Messages.Select(m => m.Uid));
        Assert.Equal("Filter_All · Sort_Sender", list.FilterLabel);
        Assert.Equal(3u, list.SelectedMessage?.Uid);
        Assert.False(list.HasMore);

        // En direct, puis relu : à sa place dans l'ordre choisi.
        list.InsertNewest(account.Id, "INBOX", [From(4, "Chloé")]);
        Assert.Equal([2u, 4, 3, 1], list.Messages.Select(m => m.Uid));
        _mail.Messages["INBOX"].AddRange([From(4, "Chloé"), From(5, "Anna")]);
        Assert.Empty(await list.RefreshAsync());
        Assert.Equal([5u, 2, 4, 3, 1], list.Messages.Select(m => m.Uid));

        // Gardé pour le prochain lancement ; le retour à l'ordre habituel aussi.
        Assert.Equal(MessageSort.Sender, List().Sort);
        await list.ApplySortAsync(MessageSort.Newest);
        Assert.Equal([5u, 4, 3, 2, 1], list.Messages.Select(m => m.Uid));
        Assert.Equal(MessageSort.Newest, _settings.Current.MessageSort);
    }

    [Fact]
    public async Task A_very_large_folder_says_that_only_part_of_it_is_sorted()
    {
        var account = AddAccount("alice@example.org");
        _mail.Messages["INBOX"] = [.. Enumerable.Range(1, MessageListViewModel.SortedCount + 10).Select(i => From((uint)i, "Bob", i))];
        var list = new MessageListViewModel(_mail, _cache, new Support.KeyStrings(), new FixedTime(Now), settings: _settings);
        await list.ShowAsync(account, new MailFolderInfo("INBOX", "INBOX", 0, FolderRole.Inbox, true, 0, 0), "Boîte");

        await list.ApplySortAsync(MessageSort.Oldest);
        Assert.Equal(11u, list.Messages[0].Uid);
        Assert.Equal("Sort_Partial(2000)", list.SortNotice);

        await list.LoadMoreAsync();
        Assert.Equal([1u, 2, 3], list.Messages.Take(3).Select(m => m.Uid));
        Assert.Equal(2010, list.Messages.Count);
        Assert.Null(list.SortNotice);
    }

    [Fact]
    public async Task The_unified_inbox_is_sorted_across_accounts()
    {
        var (alice, bob) = (AddAccount("alice@example.org"), AddAccount("bob@example.org"));
        _mail.Messages["INBOX"] = [From(1, "Zoé"), From(2, "Bob")];
        var list = new MessageListViewModel(_mail, _cache, new Support.KeyStrings(), new FixedTime(Now), settings: _settings);
        await list.ApplySortAsync(MessageSort.Sender);

        await list.ShowUnifiedAsync([alice, bob], "Toutes");

        Assert.Equal([2u, 2, 1, 1], list.Messages.Select(m => m.Uid));
        Assert.Equal(2, list.Messages.Take(2).Select(m => m.AccountId).Distinct().Count());
        Assert.False(list.IsLoading);
        await list.ApplySortAsync(MessageSort.Newest);
        Assert.Equal([2u, 2, 1, 1], list.Messages.Select(m => m.Uid));
    }
}
