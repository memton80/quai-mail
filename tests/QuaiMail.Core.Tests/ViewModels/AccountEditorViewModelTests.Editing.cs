using QuaiMail.Core.Accounts;
using QuaiMail.Core.ViewModels;

namespace QuaiMail.Core.Tests.ViewModels;

/// <summary>« Modifier ce compte » : mêmes vérifications que l'ajout, jamais de réglage enregistré sans avoir marché.</summary>
public sealed partial class AccountEditorViewModelTests
{
    [Fact]
    public async Task Changing_only_the_name_needs_no_connection_and_keeps_the_password()
    {
        var before = await AddedAsync();
        var connections = _imap.ConnectionCount;
        var editor = Editor();
        editor.Edit(before);

        Assert.True(editor.IsEditing);
        Assert.Equal((before.Address, before.UserName, "localhost", (double)_smtp.Port, 1), (editor.Address, editor.UserName, editor.ImapHost, editor.SmtpPort, editor.SmtpSecurityIndex));
        Assert.Equal(string.Empty, editor.Password);
        editor.DisplayName = "Alice M.";
        var after = await editor.SaveAsync(TestContext.Current.CancellationToken);

        Assert.Equal(before with { DisplayName = "Alice M." }, after);
        Assert.Equal(after, Assert.Single(_accounts.All));
        Assert.Equal(_imap.Password, _credentials.GetPassword(before.Id));
        Assert.Equal(connections, _imap.ConnectionCount);
    }

    [Fact]
    public async Task Aliases_are_written_one_per_line_and_checked()
    {
        var before = await AddedAsync();
        var editor = Editor();
        editor.Edit(before);
        editor.Aliases = "Boutique <contact@example.org>\rpas une adresse";
        Assert.Null(await editor.SaveAsync(TestContext.Current.CancellationToken));
        Assert.Equal("AccountEditor_InvalidAlias(pas une adresse)", editor.ErrorMessage);

        // Vides, doublons et adresse du compte : ignorés.
        editor.Aliases = $"Boutique <contact@example.org>\r\r{before.Address}\rCONTACT@example.org\ralice.m@example.net";
        Assert.NotNull(await editor.SaveAsync(TestContext.Current.CancellationToken));
        Assert.Equal([new MailAlias("contact@example.org", "Boutique"), new MailAlias("alice.m@example.net", "")], _accounts.All.Single().Aliases);

        var again = Editor();
        again.Edit(_accounts.All.Single());
        Assert.Equal("Boutique <contact@example.org>\nalice.m@example.net", again.Aliases);
        again.Aliases = " ";
        await again.SaveAsync(TestContext.Current.CancellationToken);
        Assert.Null(_accounts.All.Single().Aliases);
    }

    [Fact]
    public async Task A_new_password_replaces_the_old_one_only_once_accepted()
    {
        var before = await AddedAsync();
        var old = _imap.Password;
        var editor = Editor();
        editor.Edit(before);

        editor.Password = "pas le bon";
        Assert.Null(await editor.SaveAsync(TestContext.Current.CancellationToken));
        Assert.Equal($"MailError_Format(IMAP,localhost:{_imap.Port},MailError_Authentication)", editor.ErrorMessage);
        Assert.Equal(old, _credentials.GetPassword(before.Id));

        _imap.Password = _smtp.Password = "nouveau mot de passe";
        editor.Password = "nouveau mot de passe";
        Assert.NotNull(await editor.SaveAsync(TestContext.Current.CancellationToken));
        Assert.Equal("nouveau mot de passe", _credentials.GetPassword(before.Id));
        Assert.Equal(string.Empty, editor.Password);
        Assert.Equal(before, Assert.Single(_accounts.All));
    }

    [Fact]
    public async Task Changed_servers_are_checked_with_the_stored_password_before_being_saved()
    {
        var before = await AddedAsync();
        var editor = Editor();
        editor.Edit(before);

        editor.ImapPort = 1;
        Assert.Null(await editor.SaveAsync(TestContext.Current.CancellationToken));
        Assert.Equal(before, Assert.Single(_accounts.All));
        Assert.True(editor.ShowServerSettings);

        editor.ImapHost = "un nom/impossible";
        Assert.Null(await editor.SaveAsync(TestContext.Current.CancellationToken));
        Assert.Equal("AccountEditor_InvalidServer", editor.ErrorMessage);

        editor.ImapHost = "127.0.0.1";
        editor.ImapPort = _imap.Port;
        var after = await editor.SaveAsync(TestContext.Current.CancellationToken);
        Assert.Equal("127.0.0.1", after?.Imap.Host);
        Assert.Equal(before.Id, after?.Id);
        Assert.Equal(0, _smtp.SendAttempts);
    }

    [Fact]
    public async Task An_account_whose_password_was_lost_asks_for_it()
    {
        var before = await AddedAsync();
        _credentials.Remove(before.Id);
        var editor = Editor();
        editor.Edit(before);
        editor.ImapHost = "127.0.0.1";

        Assert.Null(await editor.SaveAsync(TestContext.Current.CancellationToken));
        Assert.Equal("AccountEditor_MissingPassword", editor.ErrorMessage);
    }

    [Fact]
    public async Task A_browser_account_only_lets_its_name_change()
    {
        var google = new Account
        {
            Address = "alice@gmail.com", UserName = "alice@gmail.com", Auth = AccountAuth.Google,
            Imap = new MailServer { Host = "imap.gmail.com", Port = 993 }, Smtp = new MailServer { Host = "smtp.gmail.com", Port = 465 },
        };
        _accounts.Save(google);
        var editor = Editor();
        editor.Edit(google);

        Assert.False(editor.CanEditServers);
        editor.DisplayName = "Alice (perso)";
        editor.Signature = "Alice\r\n\r\n";
        Assert.Equal(google with { DisplayName = "Alice (perso)", Signature = "Alice" }, await editor.SaveAsync(TestContext.Current.CancellationToken));
        editor.Signature = "  ";
        Assert.Null((await editor.SaveAsync(TestContext.Current.CancellationToken))!.Signature);
    }

    private async Task<Account> AddedAsync()
    {
        var editor = Editor();
        editor.Address = "alice@example.org";
        editor.DisplayName = "Alice";
        editor.Password = _imap.Password;
        FillServers(editor);
        return await editor.SaveAsync(TestContext.Current.CancellationToken) ?? throw new InvalidOperationException(editor.ErrorMessage);
    }
}
