using System.Text.RegularExpressions;
using MimeKit;
using QuaiMail.Core.Compose;

namespace QuaiMail.Core.Reading;

/// <summary>
/// Façons de quitter une liste de diffusion annoncées par ses mails (en-tête <c>List-Unsubscribe</c>, RFC 2369). Rien n'est
/// demandé à la lecture : seulement quand l'utilisateur le veut.
/// </summary>
/// <param name="OneClick">Adresse à appeler sans rien ouvrir (<c>List-Unsubscribe-Post</c>, RFC 8058) : HTTPS seulement.</param>
/// <param name="Page">Page à ouvrir dans le navigateur.</param>
/// <param name="Mail">Mail à envoyer.</param>
public sealed partial record UnsubscribeInfo(Uri? OneClick, Uri? Page, MailtoLink? Mail)
{
    private const int MaxAddresses = 10;

    public static UnsubscribeInfo? From(MimeMessage message)
    {
        ArgumentNullException.ThrowIfNull(message);
        if (message.Headers["List-Unsubscribe"] is not { Length: > 0 } header)
        {
            return null;
        }

        Uri? page = null;
        Uri? secure = null;
        MailtoLink? mail = null;
        foreach (Match match in Bracketed().Matches(header).Take(MaxAddresses))
        {
            var address = Spaces().Replace(match.Groups[1].Value, string.Empty);
            if (!Uri.TryCreate(address, UriKind.Absolute, out var uri))
            {
                continue;
            }

            if (uri.Scheme == Uri.UriSchemeMailto)
            {
                mail ??= MailtoLink.TryParse(address, out var link) ? link : null;
            }
            else if (uri.Scheme is "http" or "https")
            {
                page ??= uri;
                secure ??= IsPublicSite(uri) ? uri : null;
            }
        }

        var oneClick = message.Headers["List-Unsubscribe-Post"]?.Contains("List-Unsubscribe=One-Click", StringComparison.OrdinalIgnoreCase) == true ? secure : null;
        return page is null && mail is null ? null : new UnsubscribeInfo(oneClick, page, mail);
    }

    /// <summary>Un vrai site public, en HTTPS : un mail ne doit pas pouvoir viser un appareil du réseau local.</summary>
    internal static bool IsPublicSite(Uri uri) =>
        uri is { Scheme: "https", IsDefaultPort: true, HostNameType: UriHostNameType.Dns, UserInfo: "" }
        && uri.IdnHost.Contains('.', StringComparison.Ordinal)
        && !LocalNames.Any(name => uri.IdnHost.EndsWith(name, StringComparison.OrdinalIgnoreCase));

    private static readonly string[] LocalNames = [".local", ".localhost", ".internal", ".intranet", ".lan", ".home", ".home.arpa", ".corp"];

    [GeneratedRegex("<([^<>]+)>")]
    private static partial Regex Bracketed();

    [GeneratedRegex(@"\s+")]
    private static partial Regex Spaces();
}
