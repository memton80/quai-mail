using QuaiMail.Core.Mail;

namespace QuaiMail.Core.Tests.ViewModels;

/// <summary>Étoile depuis la liste, sur une sélection, et filtre « Avec étoile ».</summary>
public sealed partial class MailViewModelsTests
{
    [Fact]
    public async Task A_star_is_set_from_the_list_on_one_mail_or_a_selection_in_one_command_per_folder()
    {
        var (mailbox, account) = await OpenInboxAsync();
        var rows = mailbox.Messages.Messages;
        mailbox.Messages.SelectedMessage = rows[0];
        await WaitForAsync(() => mailbox.Reader.Content?.Uid == 4 && !mailbox.Reader.IsLoading);

        Assert.Equal(1, await mailbox.SetFlaggedAsync([rows[1]], flagged: true));
        Assert.True(rows[1].IsFlagged);
        Assert.Equal(4u, mailbox.Reader.Uid);

        // Sélection : seuls ceux qui changent sont demandés au serveur ; le mail ouvert et le cache suivent.
        Assert.Equal(3, await mailbox.SetFlaggedAsync([.. rows], flagged: true));
        Assert.Equal("flags INBOX 4,2,1", _mail.Batches[^1]);
        Assert.True(mailbox.Reader.IsFlagged);
        Assert.All(_cache.GetMessages(account.Id, "INBOX", 0, 10), m => Assert.True(m.IsFlagged));
        Assert.Equal(4, _cache.GetMessages(account.Id, "INBOX", 0, 10, ReadFilter.Flagged).Count);

        _mail.FailingFolder = "INBOX";
        Assert.Equal(0, await mailbox.SetFlaggedAsync([rows[0]], flagged: false));
        Assert.True(rows[0].IsFlagged);
        Assert.True(mailbox.HasError);
    }

    [Fact]
    public async Task The_star_filter_shows_only_starred_mails()
    {
        var (mailbox, _) = await OpenInboxAsync();
        _mail.Messages["INBOX"][1] = Header(2) with { IsFlagged = true };

        await mailbox.Messages.ShowFlaggedOnlyCommand.ExecuteAsync(null);

        Assert.True(mailbox.Messages.IsFilterFlagged);
        Assert.Equal("Filter_Flagged", mailbox.Messages.FilterLabel);
        Assert.Equal([2u], mailbox.Messages.Messages.Select(m => m.Uid));
        _mail.Messages["INBOX"][1] = Header(2);
        await mailbox.RefreshAsync();
        Assert.Equal("Filter_NoFlagged", mailbox.Messages.EmptyTitle);
        Assert.Empty(mailbox.Messages.Messages);
    }
}
