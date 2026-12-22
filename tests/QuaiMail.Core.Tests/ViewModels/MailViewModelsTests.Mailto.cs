using QuaiMail.Core.Compose;

namespace QuaiMail.Core.Tests.ViewModels;

/// <summary>Lien mailto: d'un mail : la rédaction de Quai Mail, sans passer par une autre messagerie.</summary>
public sealed partial class MailViewModelsTests
{
    [Fact]
    public async Task A_mailto_link_opens_a_prefilled_draft_here_and_web_links_still_ask()
    {
        var (mailbox, account) = await OpenInboxAsync();
        mailbox.Messages.SelectedMessage = mailbox.Messages.Messages[0];
        await WaitForAsync(() => mailbox.Reader.Content?.Uid == 4 && !mailbox.Reader.IsLoading);
        var asked = new List<(MailtoLink Link, string? AccountId)>();
        mailbox.Reader.Compose = (link, accountId) =>
        {
            asked.Add((link, accountId));
            return Task.FromResult(true);
        };

        Assert.True(await mailbox.Reader.OpenLinkAsync(new Uri("mailto:lea@example.org?subject=Devis%20%26%20plan&cc=bob@example.org")));

        var (link, id) = Assert.Single(asked);
        Assert.Equal(("lea@example.org", "bob@example.org", "Devis & plan", account.Id), (link.To, link.Cc, link.Subject, id));
        Assert.Empty(Launcher.Opened);
        Assert.Empty(_dialogs.Confirmations);

        _dialogs.ConfirmAnswer = false;
        Assert.False(await mailbox.Reader.OpenLinkAsync(new Uri("https://example.org/")));
        Assert.Single(_dialogs.Confirmations);
        Assert.Single(asked);
    }
}
