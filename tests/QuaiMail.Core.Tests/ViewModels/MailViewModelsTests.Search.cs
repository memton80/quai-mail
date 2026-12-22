using QuaiMail.Core.Mail;

namespace QuaiMail.Core.Tests.ViewModels;

/// <summary>Filtres de recherche, et recherche sur le serveur dans tous les dossiers.</summary>
public sealed partial class MailViewModelsTests
{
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
