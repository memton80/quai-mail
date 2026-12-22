using QuaiMail.Core.Mail;

namespace QuaiMail.Core.Tests.ViewModels;

/// <summary>Filtres de recherche, et recherche sur le serveur dans tous les dossiers.</summary>
public sealed partial class MailViewModelsTests
{
    [Fact]
    public async Task Server_search_covers_every_folder_of_the_account_and_shows_each_mail_once_at_its_date()
    {
        var (mailbox, account) = await OpenInboxAsync();
        _mail.Folders[account.Id] =
        [
            new MailFolderInfo("INBOX", "INBOX", 0, FolderRole.Inbox, true, 2, 4),
            new MailFolderInfo("Corbeille", "Corbeille", 0, FolderRole.Trash, true, 0, 0),
            new MailFolderInfo("Archives", "Archives", 0, FolderRole.None, false, 0, 0),
            new MailFolderInfo("Archives/2025", "2025", 1, FolderRole.None, true, 0, 9),
            new MailFolderInfo("Refusé", "Refusé", 0, FolderRole.None, true, 0, 9),
            new MailFolderInfo("Tous", "Tous", 0, FolderRole.None, true, 0, 9),
        ];
        await mailbox.RefreshAsync();
        mailbox.SelectedItem = mailbox.Items.Single(i => i.Folder?.FullName == "Archives/2025");
        await WaitForAsync(() => !mailbox.Messages.IsLoading);
        static MessageHeader Found(uint uid, int days, string id) => new(uid, "Devis " + uid, "Léa", "lea@example.org", Now.AddDays(-days), true, false, 10) { MessageId = id };
        _mail.FoundByFolder["Archives/2025"] = [Found(1, 300, "a")];
        _mail.FoundByFolder["INBOX"] = [Found(11, 2, "b")];
        _mail.FoundByFolder["Tous"] = [Found(21, 2, "b"), Found(22, 90, "c"), Found(23, 300, "a")];
        _mail.FoundByFolder["Corbeille"] = [Found(31, 1, "d")];
        _mail.SearchFailures[$"{account.Id} Refusé"] = new MailConnectionException(MailError.Protocol, "imap.example.org:993", "IMAP");
        var list = mailbox.Messages;
        await list.SearchAsync("devis");
        Assert.True(list.CanSearchServer);
        _mail.Calls.Clear();

        await list.SearchServerCommand.ExecuteAsync(null);

        Assert.Equal(["search Archives/2025 devis", "search INBOX devis", "search Refusé devis", "search Tous devis", "search Corbeille devis"], _mail.Calls);
        Assert.Equal([("Corbeille", 31u), ("INBOX", 11u), ("Tous", 22u), ("Archives/2025", 1u)], list.Messages.Select(m => (m.Folder, m.Uid)));
        Assert.True(list.HasError);
        Assert.True(list.CanSearchServer);
        Assert.False(list.IsSearchingServer);

        // Tout a répondu : plus rien à redemander.
        _mail.SearchFailures.Clear();
        await list.SearchServerCommand.ExecuteAsync(null);
        Assert.False(list.CanSearchServer);
        Assert.False(list.HasError);
        Assert.Equal(4, list.Messages.Count);
    }

    [Fact]
    public async Task Server_search_from_the_unified_inbox_covers_every_account_even_if_one_does_not_answer()
    {
        var alice = AddAccount("alice@example.org");
        var bob = AddAccount("bob@example.org");
        MailFolderInfo[] folders = [new("INBOX", "INBOX", 0, FolderRole.Inbox, true, 0, 0), new("Envoyés", "Envoyés", 0, FolderRole.Sent, true, 0, 0)];
        _mail.Folders[alice.Id] = [.. folders];
        _mail.Folders[bob.Id] = [.. folders];
        var mailbox = Mailbox();
        await mailbox.LoadAsync();
        await WaitForAsync(() => !mailbox.Messages.IsLoading);
        Assert.True(mailbox.SelectedItem?.IsUnified);
        _mail.FoundByFolder["Envoyés"] = [Header(8)];
        _mail.SearchFailures[$"{alice.Id} INBOX"] = new MailConnectionException(MailError.Timeout, "imap.example.org:993", "IMAP");
        await mailbox.Messages.SearchAsync("objet");
        _mail.Calls.Clear();

        await mailbox.Messages.SearchServerCommand.ExecuteAsync(null);

        // Injoignable dès son premier dossier : Alice n'est pas réessayée dossier par dossier ; Bob répond.
        Assert.Equal(["search INBOX objet", "search INBOX objet", "search Envoyés objet"], _mail.Calls);
        var found = Assert.Single(mailbox.Messages.Messages);
        Assert.Equal((bob.Id, "Envoyés", 8u), (found.AccountId, found.Folder, found.Uid));
        Assert.True(mailbox.Messages.HasError);
        await mailbox.Messages.EndSearchAsync();
        Assert.True(mailbox.Messages.IsUnified);
    }

    [Fact]
    public async Task Search_filters_work_with_or_without_words_and_are_always_shown_in_the_title()
    {
        var (mailbox, account) = await OpenInboxAsync();
        var list = mailbox.Messages;
        _cache.SaveMessages(account.Id, "INBOX", 1, [Header(5) with { FromName = "Léa", FromAddress = "lea@example.org", HasAttachments = true, Subject = "Devis" }]);
        _mail.Messages["INBOX"].Add(Header(5));

        list.SearchFrom = " Léa ";
        list.SearchAttachments = true;
        await list.SearchAsync(string.Empty);
        Assert.True(list.IsSearching);
        Assert.Equal([5u], list.Messages.Select(m => m.Uid));
        Assert.Equal("Search_TitleFiltersOnly(Search_FilterFrom(Léa), Search_FilterAttachment)", list.Title);

        list.SearchSince = new DateTimeOffset(2026, 11, 1, 0, 0, 0, TimeSpan.Zero);
        await list.SearchAsync("devis");
        Assert.Equal($"Search_TitleWithFilters(devis,Search_FilterFrom(Léa), Search_FilterSince({new DateOnly(2026, 11, 1).ToString("d", System.Globalization.CultureInfo.CurrentCulture)}), Search_FilterAttachment)", list.Title);
        Assert.Equal(new MailSearch { Text = "devis", From = "Léa", Since = new DateOnly(2026, 11, 1), WithAttachment = true }, list.CurrentSearch);

        // Filtres effacés : le texte seul ; plus de texte : retour au dossier.
        await list.ClearSearchFiltersAsync();
        Assert.Equal("Search_Title(devis)", list.Title);
        list.SearchAttachments = true;
        await list.EndSearchAsync();
        Assert.False(list.IsSearching);
        Assert.False(list.SearchAttachments);
        Assert.Equal("Folder_Inbox", list.Title);
    }
}
