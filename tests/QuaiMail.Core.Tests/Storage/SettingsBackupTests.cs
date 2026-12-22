using MimeKit;
using QuaiMail.Core.Accounts;
using QuaiMail.Core.Backup;
using QuaiMail.Core.Contacts;
using QuaiMail.Core.Models;
using QuaiMail.Core.Rules;
using QuaiMail.Core.Safety;
using QuaiMail.Core.Storage;
using QuaiMail.Core.Tests.Support;
using QuaiMail.Core.ViewModels;

namespace QuaiMail.Core.Tests.Storage;

public sealed class SettingsBackupTests : IDisposable
{
    private readonly TempDirectory _temp = new();

    public void Dispose() => _temp.Dispose();

    /// <summary>Un ordinateur : ses fichiers, dans son dossier.</summary>
    private sealed class Computer
    {
        public Computer(string directory)
        {
            var paths = new AppPaths(directory);
            Settings = new JsonSettingsService(paths);
            Accounts = new AccountStore(paths);
            Trusted = new TrustedSenders(paths);
            Blocked = new BlockedSenders(paths);
            Contacts = new ContactBook(paths);
            Rules = new RuleStore(paths);
            Backup = new SettingsBackup(Settings, Accounts, Trusted, Blocked, Contacts, Rules);
            View = new BackupViewModel(Backup, Files, new KeyStrings());
        }

        public JsonSettingsService Settings { get; }

        public AccountStore Accounts { get; }

        public TrustedSenders Trusted { get; }

        public BlockedSenders Blocked { get; }

        public ContactBook Contacts { get; }

        public RuleStore Rules { get; }

        public SettingsBackup Backup { get; }

        public FakeFileDialogs Files { get; } = new();

        public BackupViewModel View { get; }
    }

    private Computer New(string name) => new(Path.Combine(_temp.Path, name));

    private static Account Account(string address, string id) => new()
    {
        Id = id,
        Address = address,
        UserName = address,
        Imap = new MailServer { Host = "imap.example.org", Port = 993 },
        Smtp = new MailServer { Host = "smtp.example.org", Port = 465 },
        Aliases = [new MailAlias("alias-" + address, "")],
        Signature = "À bientôt",
    };

    [Fact]
    public async Task Everything_but_the_passwords_moves_to_another_computer()
    {
        var old = New("ancien");
        var credentials = new MemoryCredentialStore();
        old.Accounts.Save(Account("alice@example.org", "a1"));
        credentials.SetPassword("a1", "mot de passe secret");
        old.Settings.Update(s => (s.Theme, s.UndoSendSeconds, s.Window) = (AppTheme.Dark, 20, new WindowPlacement(1, 2, 900, 700, false)));
        old.Trusted.TrustAddress("lea@example.org");
        old.Trusted.TrustDomain("mairie.example");
        old.Blocked.Block("spam@example.com");
        old.Contacts.Remember([new MailboxAddress("Léa", "lea@example.org")]);
        old.Rules.Add(new MailRule { AccountId = "a1", From = "info", TargetFolder = "Lettres" });
        old.Files.Answer = _temp.File("réglages.json");
        await old.View.SaveAsync();
        Assert.Equal((false, $"Backup_Saved({old.Files.Answer})"), (old.View.HasFailed, old.View.Status));
        Assert.EndsWith(".json", Assert.Single(old.Files.Suggested), StringComparison.Ordinal);
        Assert.DoesNotContain("secret", File.ReadAllText(old.Files.Answer), StringComparison.OrdinalIgnoreCase);

        var fresh = New("nouveau");
        var restored = 0;
        fresh.View.Restored += (_, _) => restored++;
        fresh.Files.BackupFile = old.Files.Answer;
        await fresh.View.RestoreAsync();

        Assert.Equal((1, false, "Backup_RestoredAccounts(1)"), (restored, fresh.View.HasFailed, fresh.View.Status));
        var account = Assert.Single(fresh.Accounts.All);
        Assert.Equal(("a1", "alice@example.org", "À bientôt", "alias-alice@example.org"), (account.Id, account.Address, account.Signature, account.Aliases!.Single().Address));
        Assert.Equal((AppTheme.Dark, 20, (WindowPlacement?)null), (fresh.Settings.Current.Theme, fresh.Settings.Current.UndoSendSeconds, fresh.Settings.Current.Window));
        Assert.True(fresh.Trusted.IsTrusted("lea@example.org") && fresh.Trusted.IsTrusted("x@mairie.example") && fresh.Blocked.IsBlocked("spam@example.com"));
        Assert.Equal(("Léa", 1), (fresh.Contacts.All.Single().Name, fresh.Contacts.All.Single().Uses));
        Assert.Equal(("a1", "Lettres"), (fresh.Rules.All.Single().AccountId, fresh.Rules.All.Single().TargetFolder));
    }

    [Fact]
    public async Task Restoring_adds_what_is_missing_and_removes_nothing()
    {
        var old = New("ancien");
        old.Accounts.Save(Account("alice@example.org", "a1"));
        old.Accounts.Save(Account("bob@example.org", "b1"));
        old.Contacts.Add("Léa ancienne", "lea@example.org");
        old.Rules.Add(new MailRule { AccountId = "a1", From = "info", MarkRead = true });
        using var file = new MemoryStream();
        await old.Backup.WriteAsync(file, TestContext.Current.CancellationToken);

        // Même compte déjà là, sous un autre identifiant : il garde ses réglages, et la règle le suit.
        var other = New("autre");
        other.Accounts.Save(Account("ALICE@example.org", "z9") with { DisplayName = "Alice d'ici", Signature = null });
        other.Contacts.Add("Léa d'ici", "lea@example.org");
        other.Contacts.Add("Zoé", "zoe@example.org");
        file.Position = 0;
        Assert.Equal(1, (await other.Backup.RestoreAsync(file, TestContext.Current.CancellationToken)).Accounts);
        Assert.Equal([("z9", "Alice d'ici"), ("b1", "")], other.Accounts.All.Select(a => (a.Id, a.DisplayName)));
        Assert.Equal(["Léa d'ici", "Zoé"], other.Contacts.All.Select(c => c.Name));
        Assert.Equal("z9", other.Rules.All.Single().AccountId);
    }

    [Theory]
    [InlineData("pas du JSON")]
    [InlineData("{}")]
    [InlineData("{ \"format\": 99 }")]
    [InlineData("null")]
    public async Task Another_file_is_refused_and_changes_nothing(string text)
    {
        var computer = New("ici");
        computer.Files.BackupFile = _temp.File("autre.json");
        File.WriteAllText(computer.Files.BackupFile, text);
        await computer.View.RestoreAsync();
        Assert.Equal((true, "Backup_NotABackup"), (computer.View.HasFailed, computer.View.Status));
        Assert.Empty(computer.Accounts.All);

        // Valeurs absentes ou abîmées dans une vraie sauvegarde : ignorées, sans tout arrêter.
        File.WriteAllText(computer.Files.BackupFile, """{ "format": 1, "accounts": [ { "id": "x", "address": "pas une adresse", "userName": "x", "imap": { "host": "a", "port": 1 }, "smtp": { "host": "a", "port": 1 } } ], "contacts": null, "rules": [ { "accountId": "x", "from": "y", "markRead": true } ] }""");
        await computer.View.RestoreAsync();
        Assert.Equal((false, "Backup_Restored(0)"), (computer.View.HasFailed, computer.View.Status));
        Assert.Empty(computer.Accounts.All);
        Assert.Empty(computer.Rules.All);
    }

    /// <summary>Un réglage ajouté plus tard doit être repris par la restauration, ou écarté exprès.</summary>
    [Fact]
    public void Every_setting_is_restored_except_those_of_this_computer()
    {
        string[] local = [nameof(AppSettings.Window), nameof(AppSettings.CollapsedAccounts)];
        foreach (var property in typeof(AppSettings).GetProperties().Where(p => p.CanWrite && !local.Contains(p.Name)))
        {
            var saved = new AppSettings();
            object? other = property.GetValue(saved) switch
            {
                bool value => !value,
                int value => value + 1,
                Enum value => Enum.GetValues(value.GetType()).Cast<object>().First(v => !v.Equals(value)),
                _ => null,
            };
            Assert.True(other is not null, $"Type non prévu : {property.Name}");
            property.SetValue(saved, other);
            var restored = new AppSettings();
            restored.RestoreFrom(saved);
            Assert.True(Equals(other, property.GetValue(restored)), $"Réglage oublié par la restauration : {property.Name}");
        }
    }
}
