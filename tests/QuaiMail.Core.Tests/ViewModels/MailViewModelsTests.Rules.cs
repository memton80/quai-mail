using QuaiMail.Core.Mail;
using QuaiMail.Core.Rules;
using QuaiMail.Core.Safety;
using QuaiMail.Core.Tests.Support;
using QuaiMail.Core.ViewModels;

namespace QuaiMail.Core.Tests.ViewModels;

/// <summary>Règles de tri appliquées aux nouveaux mails.</summary>
public sealed partial class MailViewModelsTests
{
    private static MessageHeader Letter(uint uid, string from, string subject = "Objet", bool read = false) => new(uid, subject, from, $"{from.ToLowerInvariant()}@example.org", Now, read, false, 1000);

    private MailboxViewModel MailboxWith(RuleStore rules) =>
        new(_accounts, _credentials, _mail, _cache, _shell, new MessageListViewModel(_mail, _cache, new KeyStrings(), new FixedTime(Now)), Reader(), _dialogs, new KeyStrings(), settings: _settings, blocked: new BlockedSenders(_paths), rules: rules);

    [Fact]
    public async Task New_mails_are_sorted_as_they_arrive()
    {
        var account = AddAccount("alice@example.org");
        _mail.Folders[account.Id] = [new MailFolderInfo("INBOX", "INBOX", 0, FolderRole.Inbox, true, 0, 0), new MailFolderInfo("Lettres", "Lettres", 0, FolderRole.None, true, 0, 0)];
        var rules = new RuleStore(_paths);
        rules.Add(new MailRule { AccountId = account.Id, From = "info", TargetFolder = "Lettres" });
        rules.Add(new MailRule { AccountId = account.Id, Subject = "urgent", Flag = true });
        rules.Add(new MailRule { AccountId = account.Id, From = "robot", MarkRead = true });
        rules.Add(new MailRule { AccountId = "autre compte", From = "bob", TargetFolder = "Lettres" });
        var mailbox = MailboxWith(rules);
        await mailbox.LoadAsync();
        await WaitForAsync(() => !mailbox.Messages.IsLoading);

        var announced = await mailbox.ReceiveAsync(account, [Letter(9, "Bob"), Letter(8, "Info"), Letter(7, "Robot"), Letter(6, "Chef", "URGENT : budget")]);

        Assert.Equal([9u, 6], announced.Select(m => m.Uid));
        Assert.Equal([(8u, "INBOX", "Lettres")], _mail.Moves);
        Assert.Equal([(9u, false, false), (7u, true, false), (6u, false, true)], mailbox.Messages.Messages.OrderByDescending(m => m.Uid).Select(m => (m.Uid, m.IsRead, m.IsFlagged)));
        Assert.Equal((2, 1), (mailbox.InboxUnread, mailbox.Items.Single(i => i.Folder?.FullName == "Lettres").Unread));
    }

    [Fact]
    public async Task What_arrived_while_closed_is_sorted_at_the_next_start_but_never_older_mails()
    {
        var account = AddAccount("alice@example.org");
        _mail.Folders[account.Id] = [new MailFolderInfo("INBOX", "INBOX", 0, FolderRole.Inbox, true, 2, 2), new MailFolderInfo("Lettres", "Lettres", 0, FolderRole.None, true, 0, 0)];
        _mail.Messages["INBOX"] = [Letter(1, "Info"), Letter(2, "Bob")];
        var rules = new RuleStore(_paths);
        rules.Add(new MailRule { AccountId = account.Id, From = "info", TargetFolder = "Lettres" });

        // Règle toute neuve : les mails déjà là ne bougent pas.
        await MailboxWith(rules).LoadAsync();
        Assert.Empty(_mail.Moves);
        Assert.Equal(new InboxMark(1, 2), rules.MarkOf(account.Id));

        // Quai Mail fermé, deux mails arrivent, dont un déjà lu ailleurs : à l'ouverture, seul le non lu est rangé.
        _mail.Messages["INBOX"].AddRange([Letter(3, "Info"), Letter(4, "Info", read: true), Letter(5, "Bob")]);
        var mailbox = MailboxWith(rules);
        await mailbox.LoadAsync();
        Assert.Equal([(3u, "INBOX", "Lettres")], _mail.Moves);
        Assert.Equal(new InboxMark(1, 5), rules.MarkOf(account.Id));
        await mailbox.SynchronizeAsync();
        Assert.Single(_mail.Moves);

        // Serveur qui refuse : le repère ne bouge pas, on réessaiera.
        _mail.Messages["INBOX"].Add(Letter(6, "Info"));
        _mail.FailingFolder = "INBOX";
        await mailbox.SynchronizeAsync();
        Assert.Equal(5u, rules.MarkOf(account.Id)?.Uid);
        _mail.FailingFolder = null;
        await mailbox.SynchronizeAsync();
        Assert.Equal((6u, "INBOX", "Lettres"), _mail.Moves[^1]);

        // Plus de règle : le repère s'oublie.
        rules.Remove(rules.All[0].Id);
        await mailbox.SynchronizeAsync();
        Assert.Null(rules.MarkOf(account.Id));
    }

    [Fact]
    public async Task Always_moving_creates_a_rule_that_follows_the_folder()
    {
        var (_, account) = await OpenInboxAsync();
        _mail.Folders[account.Id].Add(new MailFolderInfo("Amis", "Amis", 0, FolderRole.None, true, 0, 0));
        var rules = new RuleStore(_paths);
        var mailbox = MailboxWith(rules);
        await mailbox.LoadAsync();
        await WaitForAsync(() => !mailbox.Messages.IsLoading && mailbox.Messages.Messages.Count == 4);
        var bob = mailbox.Messages.Messages.Take(2).ToList();
        var friends = mailbox.Items.Single(i => i.Folder?.FullName == "Amis");

        _dialogs.ConfirmAnswer = false;
        Assert.False(await mailbox.AlwaysMoveAsync(bob, friends));
        Assert.Empty(rules.All);
        _dialogs.ConfirmAnswer = true;
        Assert.True(await mailbox.AlwaysMoveAsync(bob, friends));
        Assert.Equal(("bob@example.org", "Amis"), (rules.All.Single().From, rules.All.Single().TargetFolder));
        Assert.Equal(2, _mail.Moves.Count);

        _dialogs.Texts.Enqueue("Copains");
        await mailbox.RenameFolderAsync(mailbox.Items.Single(i => i.Folder?.FullName == "Amis"));
        Assert.Equal("Copains", rules.All.Single().TargetFolder);
        await mailbox.DeleteFolderAsync(mailbox.Items.Single(i => i.Folder?.FullName == "Copains"));
        Assert.Empty(rules.All);
    }
}
