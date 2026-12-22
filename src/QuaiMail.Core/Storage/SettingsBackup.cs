using System.Text.Json;
using QuaiMail.Core.Accounts;
using QuaiMail.Core.Contacts;
using QuaiMail.Core.Models;
using QuaiMail.Core.Rules;
using QuaiMail.Core.Safety;

namespace QuaiMail.Core.Storage;

/// <summary>Sauvegarde des réglages : un fichier JSON lisible. Il contient des adresses, jamais un mot de passe ni un jeton.</summary>
public sealed class BackupFile
{
    public const int CurrentFormat = 1;

    public int Format { get; set; }

    /// <summary>Version de Quai Mail qui l'a écrit.</summary>
    public string? Version { get; set; }

    public DateTimeOffset CreatedAt { get; set; }

    public AppSettings? Settings { get; set; }

    public List<Account> Accounts { get; set; } = [];

    public TrustedSenderList? Trusted { get; set; }

    public TrustedSenderList? Blocked { get; set; }

    public List<Contact> Contacts { get; set; } = [];

    public List<MailRule> Rules { get; set; } = [];
}

/// <param name="Accounts">Comptes ajoutés : leur mot de passe est à ressaisir.</param>
public sealed record RestoreResult(int Accounts);

/// <summary>
/// Sauvegarde et restauration des réglages, pour changer d'ordinateur. Les mots de passe restent dans le coffre de Windows et
/// ne sont pas dans le fichier. Restaurer ajoute ce qui manque et remplace les réglages d'affichage ; rien n'est retiré : ni
/// compte, ni contact, ni règle.
/// </summary>
public sealed class SettingsBackup(
    ISettingsService settings,
    AccountStore accounts,
    TrustedSenders trusted,
    BlockedSenders blocked,
    ContactBook contacts,
    RuleStore rules,
    TimeProvider? time = null)
{
    private const long MaxSize = 10 * 1024 * 1024;

    public Task WriteAsync(Stream destination, CancellationToken cancellationToken = default) =>
        JsonSerializer.SerializeAsync(
            destination,
            new BackupFile
            {
                Format = BackupFile.CurrentFormat,
                Version = AppInfo.Version,
                CreatedAt = (time ?? TimeProvider.System).GetUtcNow(),
                Settings = settings.Current,
                Accounts = [.. accounts.All],
                Trusted = new TrustedSenderList { Addresses = [.. trusted.Addresses], Domains = [.. trusted.Domains] },
                Blocked = new TrustedSenderList { Addresses = [.. blocked.Addresses], Domains = [.. blocked.Domains] },
                Contacts = [.. contacts.All],
                Rules = [.. rules.All],
            },
            QuaiMailJsonContext.Default.BackupFile,
            cancellationToken);

    /// <exception cref="InvalidDataException">Ce n'est pas une sauvegarde de Quai Mail, ou elle vient d'une version plus récente.</exception>
    public async Task<RestoreResult> RestoreAsync(Stream source, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(source);
        if (source.CanSeek && source.Length > MaxSize)
        {
            throw new InvalidDataException("Fichier trop gros pour une sauvegarde.");
        }

        BackupFile file;
        try
        {
            file = await JsonSerializer.DeserializeAsync(source, QuaiMailJsonContext.Default.BackupFile, cancellationToken) ?? new BackupFile();
        }
        catch (JsonException ex)
        {
            throw new InvalidDataException("Fichier illisible.", ex);
        }

        if (file.Format is < 1 or > BackupFile.CurrentFormat)
        {
            throw new InvalidDataException("Format de sauvegarde inconnu.");
        }

        if (file.Settings is { } saved)
        {
            saved.Normalize();
            settings.Update(s => s.RestoreFrom(saved));
        }

        var added = RestoreAccounts(file.Accounts ?? [], out var ids);
        foreach (var address in file.Trusted?.Addresses ?? [])
        {
            trusted.TrustAddress(address);
        }

        foreach (var domain in file.Trusted?.Domains ?? [])
        {
            trusted.TrustDomain(domain);
        }

        foreach (var address in file.Blocked?.Addresses ?? [])
        {
            blocked.Block(address);
        }

        contacts.Import(file.Contacts ?? []);
        foreach (var rule in (file.Rules ?? []).Where(r => r?.AccountId is not null && ids.ContainsKey(r.AccountId)))
        {
            rules.Add(rule with { AccountId = ids[rule.AccountId] });
        }

        return new RestoreResult(added);
    }

    /// <summary>Ajoute les comptes absents. Celui qui est déjà là (même adresse, même serveur) garde ses réglages.</summary>
    /// <param name="ids">Identifiant dans la sauvegarde → identifiant ici (les règles le suivent).</param>
    private int RestoreAccounts(IEnumerable<Account> saved, out Dictionary<string, string> ids)
    {
        ids = new Dictionary<string, string>(StringComparer.Ordinal);
        var added = 0;
        foreach (var account in saved)
        {
            if (account is not { Id: { Length: > 0 } id, Imap.IsValid: true, Smtp.IsValid: true, UserName: not null } || !MailAddressRules.IsValidAddress(account.Address))
            {
                continue;
            }

            var known = accounts.All.FirstOrDefault(a => a.Id == id
                || (string.Equals(a.Address, account.Address, StringComparison.OrdinalIgnoreCase) && string.Equals(a.Imap.Host, account.Imap.Host, StringComparison.OrdinalIgnoreCase)));
            if (known is null)
            {
                accounts.Save(account);
                added++;
            }

            ids[id] = known?.Id ?? id;
        }

        return added;
    }
}
