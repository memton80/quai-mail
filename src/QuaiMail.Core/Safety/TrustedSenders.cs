using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using QuaiMail.Core.Accounts;
using QuaiMail.Core.Storage;

namespace QuaiMail.Core.Safety;

/// <summary>
/// Expéditeurs sûrs (<c>%LOCALAPPDATA%\QuaiMail\trusted-senders.json</c>), sur cet ordinateur seulement : une adresse,
/// ou tout un domaine (jamais celui d'une messagerie publique comme gmail.com, où n'importe qui crée une adresse). Leurs
/// mails s'affichent normalement, images comprises ; les autres passent en mode méfiant. Une adresse sûre ne protège
/// pas d'une usurpation : un échec d'authentification (DMARC, SPF, DKIM) suspend la confiance pour ce mail.
/// </summary>
public sealed class TrustedSenders : SenderListStore
{
    public TrustedSenders(AppPaths paths, ILogger<TrustedSenders>? logger = null)
        : this(paths.TrustedSendersFile, logger)
    {
    }

    public TrustedSenders(string path, ILogger<TrustedSenders>? logger = null)
        : base(path, logger ?? NullLogger<TrustedSenders>.Instance)
    {
    }

    /// <summary>L'adresse, ou son domaine (ou un domaine parent), est dans la liste.</summary>
    public bool IsTrusted(string? address) => Contains(address);

    /// <summary>Un domaine entier peut être déclaré sûr, sauf celui d'une messagerie ouverte à tous.</summary>
    public static bool CanTrustDomain(string? domain) =>
        MailAddressRules.TryNormalizeHost(domain, out var host) && host.Contains('.') && !KnownProviders.IsPublicDomain(host);

    /// <returns><c>false</c> si l'adresse est invalide ou déjà dans la liste.</returns>
    public bool TrustAddress(string? address) => AddAddress(address);

    /// <returns><c>false</c> si le domaine est invalide, public (gmail.com…) ou déjà dans la liste.</returns>
    public bool TrustDomain(string? domain) => AddDomain(domain);

    /// <summary>Adresse comparable : minuscules, domaine en ASCII (noms internationaux), <c>null</c> si invalide.</summary>
    public static string? NormalizeAddress(string? address)
    {
        if (!MailAddressRules.TryGetDomain(address, out var domain))
        {
            return null;
        }

        var trimmed = address!.Trim();
        return trimmed[..trimmed.LastIndexOf('@')].ToLowerInvariant() + "@" + domain;
    }
}
