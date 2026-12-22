using System.Net;
using System.Text.RegularExpressions;
using MimeKit;
using MimeKit.Cryptography;
using MimeKit.Text;

namespace QuaiMail.Core.Reading;

/// <summary>
/// Rôle de chaque partie d'un mail : le corps montré (et ses suites : Apple Mail coupe le texte autour de ses pièces
/// jointes), les images montrées dans le corps, et tout le reste, qui est une pièce jointe. <c>MimeMessage.Attachments</c>
/// ne suffit pas : il ne rend que les parties marquées « attachment », alors qu'un PDF ou une photo envoyés « dans le
/// corps » sont marqués « inline », ou pas marqués du tout.
/// </summary>
internal static partial class MessageParts
{
    /// <summary>Morceaux du corps dans ce format : la partie choisie par MimeKit, puis le texte qui la suit.</summary>
    public static IReadOnlyList<TextPart> Body(MimeMessage message, TextFormat format)
    {
        if (message.Body is TextPart { IsAttachment: false } only)
        {
            return (format == TextFormat.Html ? only.IsHtml : only.IsPlain) && string.IsNullOrEmpty(only.FileName) ? [only] : [];
        }

        if (message.Body is not Multipart root || !root.TryGetValue(format, out var main))
        {
            return [];
        }

        var parts = new List<TextPart> { main };
        AddWhatFollows(root, main, format, parts);
        return parts;
    }

    /// <summary>
    /// Mail chiffré ? OpenPGP : <c>multipart/encrypted</c>, sa marque <c>application/pgp-encrypted</c> où qu'elle soit
    /// (Exchange démonte l'enveloppe), ou un bloc « BEGIN PGP MESSAGE » dans le texte. S/MIME : <c>application/pkcs7-mime</c>.
    /// </summary>
    public static MailEncryption DetectEncryption(MimeMessage message, string? text)
    {
        if (message.Body is MultipartEncrypted
            || message.BodyParts.Any(p => p.ContentType.IsMimeType("application", "pgp-encrypted"))
            || text?.TrimStart().StartsWith("-----BEGIN PGP MESSAGE-----", StringComparison.Ordinal) == true)
        {
            return MailEncryption.OpenPgp;
        }

        if (message.Body?.ContentType is not { } type || !(type.IsMimeType("application", "pkcs7-mime") || type.IsMimeType("application", "x-pkcs7-mime")))
        {
            return MailEncryption.None;
        }

        return type.Parameters.TryGetValue("smime-type", out string? kind) && kind.StartsWith("signed", StringComparison.OrdinalIgnoreCase)
            ? MailEncryption.SmimeSigned
            : MailEncryption.Smime;
    }

    /// <summary>HTML des morceaux, à la suite (un morceau en texte brut devient un paragraphe) ; <c>null</c> s'il n'y en a pas.</summary>
    public static string? JoinHtml(IReadOnlyList<TextPart> parts) =>
        parts.Count == 0 ? null : string.Join("\n", parts.Select(p => p.IsHtml ? GetText(p) : PlainToHtml(GetText(p))));

    /// <summary>Texte des morceaux, à la suite ; <c>null</c> s'il n'y en a pas.</summary>
    public static string? JoinText(IReadOnlyList<TextPart> parts) =>
        parts.Count == 0 ? null : string.Join("\n", parts.Select(p => p.IsHtml ? Compose.HtmlText.ToPlainText(GetText(p)) : GetText(p)));

    /// <summary>Texte brut en fragment HTML, ses liens rendus cliquables (nettoyé ensuite comme le reste).</summary>
    public static string PlainToHtml(string text) =>
        $"<div class=\"mail-plain\">{new TextToHtml { OutputHtmlFragment = true }.Convert(text)}</div>";

    /// <summary>Pièces jointes à proposer, dans l'ordre du mail.</summary>
    /// <param name="shown">Morceaux de texte déjà montrés.</param>
    /// <param name="html">Corps HTML : une image qu'il montre (<c>cid:</c>) n'est pas proposée en plus.</param>
    public static IEnumerable<MimeEntity> Attachments(MimeMessage message, IReadOnlySet<TextPart> shown, string? html)
    {
        var inBody = ReferencedImages(html);
        var alternatives = Alternatives(message.Body);
        foreach (var entity in message.BodyParts)
        {
            if (entity.IsAttachment)
            {
                yield return entity;
                continue;
            }

            var hidden = entity switch
            {
                TextPart text => shown.Contains(text) || (string.IsNullOrEmpty(text.FileName) && (text.IsPlain || text.IsHtml || alternatives.Contains(text))),
                TextRfc822Headers => true,
                MessagePart => false,
                MimePart part when part.ContentId is { Length: > 0 } id && IsImage(part) => inBody.Contains(TrimId(id)),
                _ => IsTechnical(entity.ContentType),
            };
            if (!hidden)
            {
                yield return entity;
            }
        }
    }

    /// <summary>Identifiants <c>cid:</c> cités par le HTML (sans chevrons).</summary>
    public static HashSet<string> ReferencedImages(string? html) =>
        string.IsNullOrEmpty(html)
            ? []
            : [.. ContentIdReference().Matches(html).Select(m => TrimId(Unescape(m.Groups[1].Value)))];

    public static string TrimId(string id) => id.Trim('<', '>', ' ').ToLowerInvariant();

    public static bool IsImage(MimeEntity entity) => entity.ContentType.MediaType.Equals("image", StringComparison.OrdinalIgnoreCase);

    /// <summary>Texte d'une partie, lignes « format=flowed » recollées (comme MimeKit pour le corps).</summary>
    public static string GetText(TextPart part)
    {
        if (!part.IsFlowed)
        {
            return part.Text;
        }

        var converter = new FlowedToText();
        if (part.ContentType.Parameters.TryGetValue("delsp", out string? delsp))
        {
            converter.DeleteSpace = string.Equals(delsp, "yes", StringComparison.OrdinalIgnoreCase);
        }

        return converter.Convert(part.Text);
    }

    /// <summary>
    /// Texte placé après <paramref name="main"/> dans les parties « mélangées » qui le contiennent : suite du message
    /// (Apple Mail), pied de page d'une liste de diffusion.
    /// </summary>
    /// <returns><c>true</c> si <paramref name="parent"/> contient <paramref name="main"/>.</returns>
    private static bool AddWhatFollows(Multipart parent, TextPart main, TextFormat format, List<TextPart> parts)
    {
        for (var i = 0; i < parent.Count; i++)
        {
            if (!ReferenceEquals(parent[i], main) && !(parent[i] is Multipart nested && AddWhatFollows(nested, main, format, parts)))
            {
                continue;
            }

            if (parent is not (MultipartAlternative or MultipartRelated or MultipartSigned or MultipartEncrypted or MultipartReport))
            {
                foreach (var next in parent.Skip(i + 1))
                {
                    if (next is TextPart { IsAttachment: false } text && (text.IsPlain || text.IsHtml) && string.IsNullOrEmpty(text.FileName))
                    {
                        parts.Add(text);
                    }
                    else if (next is Multipart more && (more.TryGetValue(format, out var body) || more.TryGetValue(TextFormat.Plain, out body) || more.TryGetValue(TextFormat.Html, out body)))
                    {
                        parts.Add(body);
                    }
                }
            }

            return true;
        }

        return false;
    }

    /// <summary>Parties qui sont une autre version du même texte (HTML, texte, AMP…) : jamais des pièces jointes.</summary>
    private static HashSet<MimeEntity> Alternatives(MimeEntity? entity)
    {
        var found = new HashSet<MimeEntity>();
        void Walk(MimeEntity? node)
        {
            if (node is Multipart multipart)
            {
                foreach (var child in multipart)
                {
                    if (multipart is MultipartAlternative)
                    {
                        found.Add(child);
                    }

                    Walk(child);
                }
            }
        }

        Walk(entity);
        return found;
    }

    /// <summary>Parties écrites pour les logiciels (accusés de distribution, marque de chiffrement OpenPGP) : rien à enregistrer.</summary>
    internal static bool IsTechnical(ContentType type) =>
        type.IsMimeType("message", "delivery-status")
        || type.IsMimeType("message", "disposition-notification")
        || type.IsMimeType("message", "feedback-report")
        || type.IsMimeType("application", "pgp-encrypted");

    /// <summary>Signature du mail lui-même (OpenPGP, S/MIME) : pas un document joint par l'expéditeur.</summary>
    internal static bool IsSignature(ContentType type) =>
        type.IsMimeType("application", "pgp-signature")
        || type.IsMimeType("application", "pkcs7-signature")
        || type.IsMimeType("application", "x-pkcs7-signature");

    private static string Unescape(string id)
    {
        try
        {
            return Uri.UnescapeDataString(WebUtility.HtmlDecode(id));
        }
        catch (UriFormatException)
        {
            return id;
        }
    }

    [GeneratedRegex(@"cid:([^""'\s>)]+)", RegexOptions.IgnoreCase)]
    private static partial Regex ContentIdReference();
}
