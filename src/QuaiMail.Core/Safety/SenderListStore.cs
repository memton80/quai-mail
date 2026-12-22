using System.Text.Json;
using Microsoft.Extensions.Logging;
using QuaiMail.Core.Accounts;
using QuaiMail.Core.Storage;

namespace QuaiMail.Core.Safety;

/// <summary>Contenu d'une liste d'expéditeurs (<c>trusted-senders.json</c>, <c>blocked-senders.json</c>).</summary>
public sealed class TrustedSenderList
{
    /// <summary>Adresses, en minuscules, domaine en ASCII.</summary>
    public List<string> Addresses { get; set; } = [];

    /// <summary>Domaines (sous-domaines compris), en minuscules et en ASCII.</summary>
    public List<string> Domains { get; set; } = [];
}

/// <summary>
/// Liste d'expéditeurs gardée sur cet ordinateur seulement : des adresses, ou des domaines entiers (jamais celui d'une
/// messagerie publique comme gmail.com, où n'importe qui crée une adresse). Son contenu n'est jamais journalisé.
/// </summary>
public abstract class SenderListStore
{
    private readonly string _path;
    private readonly ILogger _logger;
    private readonly Lock _gate = new();
    private TrustedSenderList? _list;

    private protected SenderListStore(string path, ILogger logger)
    {
        _path = path;
        _logger = logger;
    }

    /// <summary>Déclenché après chaque ajout ou retrait enregistré.</summary>
    public event EventHandler? Changed;

    public IReadOnlyList<string> Addresses
    {
        get
        {
            lock (_gate)
            {
                return [.. Load().Addresses];
            }
        }
    }

    public IReadOnlyList<string> Domains
    {
        get
        {
            lock (_gate)
            {
                return [.. Load().Domains];
            }
        }
    }

    public bool IsEmpty
    {
        get
        {
            lock (_gate)
            {
                return Load() is { Addresses.Count: 0, Domains.Count: 0 };
            }
        }
    }

    /// <summary>L'adresse, ou son domaine (ou un domaine parent), est dans la liste.</summary>
    protected bool Contains(string? address)
    {
        if (TrustedSenders.NormalizeAddress(address) is not { } normalized)
        {
            return false;
        }

        var domain = normalized[(normalized.LastIndexOf('@') + 1)..];
        lock (_gate)
        {
            var list = Load();
            return list.Addresses.Contains(normalized, StringComparer.Ordinal)
                || list.Domains.Any(d => domain == d || domain.EndsWith("." + d, StringComparison.Ordinal));
        }
    }

    /// <returns><c>false</c> si l'adresse est invalide ou déjà dans la liste.</returns>
    protected bool AddAddress(string? address) =>
        TrustedSenders.NormalizeAddress(address) is { } normalized && Change(list => Insert(list.Addresses, normalized));

    /// <returns><c>false</c> si le domaine est invalide, public (gmail.com…) ou déjà dans la liste.</returns>
    protected bool AddDomain(string? domain) =>
        TrustedSenders.CanTrustDomain(domain) && MailAddressRules.TryNormalizeHost(domain, out var host) && Change(list => Insert(list.Domains, host));

    /// <summary>Retire une adresse ou un domaine de la liste.</summary>
    public bool Remove(string entry) =>
        Change(list => list.Addresses.Remove(entry) | list.Domains.Remove(entry));

    private static bool Insert(List<string> entries, string entry)
    {
        if (entries.Contains(entry, StringComparer.Ordinal))
        {
            return false;
        }

        entries.Add(entry);
        entries.Sort(StringComparer.Ordinal);
        return true;
    }

    private bool Change(Func<TrustedSenderList, bool> change)
    {
        lock (_gate)
        {
            var current = Load();
            var updated = new TrustedSenderList { Addresses = [.. current.Addresses], Domains = [.. current.Domains] };
            if (!change(updated))
            {
                return false;
            }

            // Écriture d'abord : en cas d'échec, la liste en mémoire reste celle du disque.
            JsonFile.Write(_path, updated, QuaiMailJsonContext.Default.TrustedSenderList);
            _list = updated;
        }

        Changed?.Invoke(this, EventArgs.Empty);
        return true;
    }

    private TrustedSenderList Load()
    {
        if (_list is not null)
        {
            return _list;
        }

        try
        {
            var read = JsonFile.Read(_path, QuaiMailJsonContext.Default.TrustedSenderList) ?? new TrustedSenderList();
            _list = new TrustedSenderList
            {
                Addresses = [.. (read.Addresses ?? []).Select(TrustedSenders.NormalizeAddress).OfType<string>().Distinct(StringComparer.Ordinal).Order(StringComparer.Ordinal)],
                Domains = [.. (read.Domains ?? []).Where(TrustedSenders.CanTrustDomain).Select(d => MailAddressRules.TryNormalizeHost(d, out var h) ? h : null).OfType<string>().Distinct(StringComparer.Ordinal).Order(StringComparer.Ordinal)],
            };
        }
        catch (Exception ex) when (ex is JsonException or NotSupportedException or IOException or UnauthorizedAccessException)
        {
            _logger.LogWarning("Liste d'expéditeurs {File} illisible ({Error}), mise de côté", Path.GetFileName(_path), ex.GetType().Name);
            try
            {
                JsonFile.Quarantine(_path);
            }
            catch (Exception quarantine) when (quarantine is IOException or UnauthorizedAccessException)
            {
                // Le fichier reste en place ; il sera remplacé au prochain enregistrement.
            }

            _list = new TrustedSenderList();
        }

        return _list;
    }
}
