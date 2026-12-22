using MimeKit;
using QuaiMail.Core.Accounts;
using QuaiMail.Core.Compose;
using QuaiMail.Core.Drafts;
using QuaiMail.Core.Reading;
using QuaiMail.Core.Storage;
using QuaiMail.Core.Tests.Support;
using QuaiMail.Core.ViewModels;

namespace QuaiMail.Core.Tests.Accounts;

/// <summary>Alias d'envoi d'un compte.</summary>
public sealed class AliasTests : IDisposable
{
    private readonly TempDirectory _temp = new();
    private readonly AppPaths _paths;
    private readonly AccountStore _accounts;
    private readonly DraftStore _drafts;
    private readonly FakeMailService _mail = new();
    private readonly Account _account = new()
    {
        Address = "alice@example.org",
        DisplayName = "Alice",
        UserName = "alice",
        Imap = new MailServer { Host = "imap.example.org", Port = 993 },
        Smtp = new MailServer { Host = "smtp.example.org", Port = 465 },
        Aliases = [new MailAlias("contact@example.org", "Boutique d'Alice"), new MailAlias("alice.m@example.net", "")],
    };

    public AliasTests()
    {
        _paths = new AppPaths(_temp.Path);
        _accounts = new AccountStore(_paths);
        _drafts = new DraftStore(_paths);
        _accounts.Save(_account);
    }

    public void Dispose() => _temp.Dispose();

    private static MessageContent Mail(string from, string to, string? cc = null)
    {
        var message = new MimeMessage([MailboxAddress.Parse(from)], InternetAddressList.Parse(to), "Question", new TextPart("plain") { Text = "Bonjour" });
        if (cc is not null)
        {
            message.Cc.AddRange(InternetAddressList.Parse(cc));
        }

        return MessageContent.FromMime(1, message);
    }

    [Fact]
    public void Aliases_are_kept_with_the_account_and_absent_from_older_files()
    {
        var read = new AccountStore(_paths).All.Single();
        Assert.Equal(_account.Aliases, read.Aliases);
        Assert.Equal([("Alice", "alice@example.org"), ("Boutique d'Alice", "contact@example.org"), ("Alice", "alice.m@example.net")], read.Senders.Select(s => (s.DisplayName, s.Address)));
        Assert.All(read.Senders, s => Assert.Equal((_account.Id, "alice"), (s.Id, s.UserName)));
        _accounts.Save(_account with { Aliases = null });
        Assert.DoesNotContain("aliases", File.ReadAllText(_paths.AccountsFile), StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void A_reply_leaves_from_the_address_the_mail_was_sent_to()
    {
        Assert.Equal("contact@example.org", ReplyBuilder.Reply(Mail("lea@example.org", "Contact@example.org"), _account, all: false).From);
        Assert.Null(ReplyBuilder.Reply(Mail("lea@example.org", "contact@example.org", "alice@example.org"), _account, all: false).From);
        Assert.Null(ReplyBuilder.Reply(Mail("lea@example.org", "liste@example.org"), _account, all: false).From);
        Assert.Equal("alice.m@example.net", ReplyBuilder.Forward(Mail("lea@example.org", "alice.m@example.net"), _account).From);

        // À tous : jamais à l'une de ses propres adresses ; relance de son propre message : à son destinataire.
        var all = ReplyBuilder.Reply(Mail("lea@example.org", "contact@example.org, bob@example.org", "alice@example.org, zoe@example.org"), _account, all: true);
        Assert.Equal(("lea@example.org, bob@example.org", "zoe@example.org"), (all.To, all.Cc));
        var own = ReplyBuilder.Reply(Mail("contact@example.org", "bob@example.org"), _account, all: false);
        Assert.Equal(("bob@example.org", "contact@example.org"), (own.To, own.From));
    }

    [Fact]
    public async Task The_chosen_sender_is_kept_in_the_draft_and_used_to_send()
    {
        var shell = new ShellViewModel(new FakeDialogService(), new KeyStrings(), _drafts, new WindowStateStore(_paths));
        ComposerViewModel Composer() => new(_accounts, _drafts, _mail, shell, new FakeDialogService(), new FakeFileDialogs(), new KeyStrings());
        var composer = Composer();
        await composer.NewAsync(null);
        Assert.Equal(3, composer.Accounts.Count);
        Assert.Equal(0, composer.AccountIndex);
        composer.AccountIndex = 1;
        (composer.To, composer.Subject) = ("lea@example.org", "Commande");
        composer.SaveLocal();

        var id = composer.Draft!.Id;
        Assert.Equal((_account.Id, "contact@example.org"), (_drafts.Load(id)!.AccountId, _drafts.Load(id)!.From));
        shell.CurrentDraft = null;
        await composer.ResumeAsync(id);
        Assert.Equal(1, composer.AccountIndex);
        await composer.SendAsync();
        Assert.Equal("\"Boutique d'Alice\" <contact@example.org>", Assert.Single(_mail.Sent).From.ToString());

        // Alias retiré depuis : le brouillon repart de l'adresse du compte.
        await composer.NewAsync(null);
        composer.AccountIndex = 2;
        (composer.To, composer.Subject) = ("lea@example.org", "Suite");
        _accounts.Save(_account with { Aliases = null });
        await composer.SendAsync();
        Assert.Equal("alice@example.org", _mail.Sent[^1].From.Mailboxes.Single().Address);
    }
}
