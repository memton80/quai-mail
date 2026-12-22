using System.Globalization;
using System.Text.RegularExpressions;

namespace QuaiMail.Core.Mail;

/// <summary>Ordre de la liste des mails.</summary>
public enum MessageSort
{
    /// <summary>Le plus récent d'abord : l'ordre du serveur, lu page par page.</summary>
    Newest,
    Oldest,
    Sender,
    Subject,

    /// <summary>Le plus gros d'abord.</summary>
    Size,
}

/// <summary>
/// Tri des mails sur cet ordinateur : le même avec tous les serveurs (l'extension SORT d'IMAP manque à beaucoup, dont Gmail
/// et Outlook.com). À égalité, le plus récent d'abord.
/// </summary>
public static partial class MessageSorting
{
    private static readonly StringComparer Text = StringComparer.Create(CultureInfo.GetCultureInfo("fr-FR"), CompareOptions.IgnoreCase | CompareOptions.IgnoreNonSpace);

    public static List<T> Sort<T>(IEnumerable<T> items, Func<T, MessageHeader> header, MessageSort sort) =>
        sort == MessageSort.Newest ? [.. items] : [.. items.Order(Comparer<T>.Create((a, b) => Compare(header(a), header(b), sort)))];

    public static int Compare(MessageHeader a, MessageHeader b, MessageSort sort)
    {
        ArgumentNullException.ThrowIfNull(a);
        ArgumentNullException.ThrowIfNull(b);
        var first = sort switch
        {
            MessageSort.Oldest => a.Date.CompareTo(b.Date),
            MessageSort.Sender => Text.Compare(a.Sender, b.Sender),
            MessageSort.Subject => Text.Compare(SubjectKey(a.Subject), SubjectKey(b.Subject)),
            MessageSort.Size => b.Size.CompareTo(a.Size),
            _ => 0,
        };
        return first != 0 ? first : b.Date.CompareTo(a.Date);
    }

    /// <summary>Objet sans ses « Re: », « TR: », « Fwd: »… : une réponse se range avec le mail d'origine.</summary>
    public static string SubjectKey(string? subject) => Prefixes().Replace(subject ?? string.Empty, string.Empty).Trim();

    [GeneratedRegex(@"^(\s*(re|ré|tr|fw|fwd|aw|sv|wg)\s*(\[\d+\])?\s*:)+", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex Prefixes();
}
