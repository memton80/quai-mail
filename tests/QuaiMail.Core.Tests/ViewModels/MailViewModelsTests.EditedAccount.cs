using QuaiMail.Core.Accounts;
using QuaiMail.Core.Mail;

namespace QuaiMail.Core.Tests.ViewModels;

/// <summary>Volet et listes après la modification d'un compte.</summary>
public sealed partial class MailViewModelsTests
{
    [Fact]
    public async Task An_edited_account_shows_its_new_name_and_is_used_at_once()
    {
        var (mailbox, before) = await OpenInboxAsync();
        var after = before with { DisplayName = "Alice M.", Smtp = new MailServer { Host = "smtp2.example.org", Port = 465 } };
        _accounts.Save(after);

        await mailbox.OnAccountEditedAsync(before, after);
        await WaitForAsync(() => !mailbox.Messages.IsLoading);

        Assert.Equal("Alice M.", mailbox.Items[0].Title);
        Assert.Contains("disconnect " + before.Id, _mail.Calls);
        Assert.Equal(4, mailbox.Messages.Messages.Count);
        Assert.Equal(4, _cache.GetMessages(before.Id, "INBOX", 0, 10).Count);

        // Les demandes suivantes partent avec les nouveaux réglages, pas avec ceux d'avant.
        mailbox.Messages.SelectedMessage = mailbox.Messages.Messages[0];
        await WaitForAsync(() => mailbox.Reader.Content is not null);
        Assert.Same(_accounts.Find(before.Id), mailbox.Reader.Account);
    }

    [Fact]
    public async Task Another_mailbox_behind_the_same_account_forgets_what_was_cached()
    {
        var (mailbox, before) = await OpenInboxAsync();
        var after = before with { UserName = "autre@example.org" };
        _accounts.Save(after);
        _mail.Messages["INBOX"] = [Header(90)];

        await mailbox.OnAccountEditedAsync(before, after);
        await WaitForAsync(() => !mailbox.Messages.IsLoading);

        Assert.Equal([90u], mailbox.Messages.Messages.Select(m => m.Uid));
        Assert.Equal([90u], _cache.GetMessages(before.Id, "INBOX", 0, 10).Select(m => m.Uid));
    }
}
