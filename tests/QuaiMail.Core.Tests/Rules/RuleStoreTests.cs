using QuaiMail.Core.Accounts;
using QuaiMail.Core.Cache;
using QuaiMail.Core.Mail;
using QuaiMail.Core.Rules;
using QuaiMail.Core.Storage;
using QuaiMail.Core.Tests.Support;
using QuaiMail.Core.ViewModels;

namespace QuaiMail.Core.Tests.Rules;

public sealed class RuleStoreTests : IDisposable
{
    private readonly TempDirectory _temp = new();
    private readonly AppPaths _paths;

    public RuleStoreTests() => _paths = new AppPaths(_temp.Path);

    public void Dispose()
    {
        Microsoft.Data.Sqlite.SqliteConnection.ClearAllPools();
        _temp.Dispose();
    }

    private static MessageHeader Mail(string name, string address, string subject) => new(1, subject, name, address, DateTimeOffset.UnixEpoch, false, false, 1);

    [Fact]
    public void A_rule_needs_all_its_conditions_and_never_matches_everything()
    {
        var rule = new MailRule { AccountId = "a", From = "électricité", Subject = "FACTURE", TargetFolder = "Factures" };
        Assert.True(rule.Matches(Mail("Service Electricite", "info@energie.example", "Votre facture de mai")));
        Assert.False(rule.Matches(Mail("Service Electricite", "info@energie.example", "Coupure")));
        Assert.True((rule with { From = "@energie.example", Subject = "" }).Matches(Mail("X", "info@Energie.example", "Coupure")));
        Assert.False(new MailRule { AccountId = "a", TargetFolder = "Factures" }.Matches(Mail("X", "x@y.example", "Z")));
        Assert.False(new MailRule { AccountId = "a", From = "x" }.IsValid);
    }

    [Fact]
    public void Rules_are_kept_replaced_and_follow_their_folder()
    {
        var store = new RuleStore(_paths);
        Assert.False(store.Add(new MailRule { AccountId = "a", From = " " }));
        Assert.True(store.Add(new MailRule { AccountId = "a", From = "lea@example.org", TargetFolder = "Amis" }));
        Assert.True(store.Add(new MailRule { AccountId = "a", From = "LEA@example.org ", TargetFolder = "Famille", Flag = true }));
        store.Add(new MailRule { AccountId = "b", Subject = "promo", MarkRead = true });
        store.SetMark("a", new InboxMark(1, 50));
        store.RenameFolder("a", "Famille", "Proches");
        store.RenameFolder("b", "Proches", "Autre");

        var reopened = new RuleStore(_paths);
        Assert.Equal(2, reopened.All.Count);
        Assert.Equal("Proches", reopened.Match("a", Mail("Léa", "lea@example.org", ""))?.TargetFolder);
        Assert.Equal(new InboxMark(1, 50), reopened.MarkOf("a"));
        reopened.RemoveFolder("a", "Proches");
        Assert.False(reopened.HasFor("a"));
        reopened.RemoveAccount("b");
        Assert.Empty(reopened.All);

        File.WriteAllText(_paths.RulesFile, "{ abîmé");
        Assert.Empty(new RuleStore(_paths).All);
        Assert.Single(Directory.GetFiles(_temp.Path, "rules.json.corrompu-*"));
    }

    [Fact]
    public void The_settings_form_builds_a_rule_and_says_what_is_missing()
    {
        var accounts = new AccountStore(_paths);
        var account = new Account { Address = "alice@example.org", UserName = "alice", Imap = new MailServer { Host = "i.example.org", Port = 993 }, Smtp = new MailServer { Host = "s.example.org", Port = 465 } };
        accounts.Save(account);
        var cache = new MailCache(_paths.CacheDatabase);
        cache.SaveFolders(account.Id, [new MailFolderInfo("INBOX", "INBOX", 0, FolderRole.Inbox, true, 0, 0), new MailFolderInfo("Corbeille", "Corbeille", 0, FolderRole.Trash, true, 0, 0), new MailFolderInfo("Pro/2026", "2026", 1, FolderRole.None, true, 0, 0)]);
        var form = new RulesViewModel(new RuleStore(_paths), accounts, cache, new KeyStrings());
        Assert.Equal(["Rules_KeepInInbox", "Folder_Trash", "Pro/2026"], form.Folders.Select(f => f.ToString()));

        form.Add();
        Assert.Equal("Rules_NoCondition", form.ErrorMessage);
        form.From = "Bob";
        form.Add();
        Assert.Equal("Rules_NoAction", form.ErrorMessage);
        (form.Subject, form.FolderIndex, form.MarkRead) = ("devis", 2, true);
        form.Add();

        Assert.False(form.HasError);
        var item = Assert.Single(form.Items);
        Assert.Equal(("Rules_IfFrom(Bob), Rules_IfSubject(devis)", "alice@example.org : Rules_ThenMove(Pro/2026), Rules_ThenRead"), (item.Title, item.Details));
        Assert.Equal((string.Empty, 0, false), (form.From, form.FolderIndex, form.MarkRead));
        form.Remove(item);
        Assert.False(form.HasItems);
    }
}
