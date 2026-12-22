using System.Text.RegularExpressions;

namespace QuaiMail.Core.Compose;

/// <summary>Oublis courants, vérifiés au clic sur Envoyer : l'utilisateur est prévenu, il décide.</summary>
public static partial class SendChecks
{
    /// <summary>
    /// Le texte écrit ici parle d'une pièce jointe. La citation, la signature et le mail transféré ne comptent pas : ce sont
    /// les mots d'un autre, ou d'une autre fois.
    /// </summary>
    public static bool MentionsAttachment(string? subject, string? body)
    {
        var own = new List<string> { subject ?? string.Empty };
        foreach (var line in MessageComposer.Normalize(body).Split('\n'))
        {
            if (line == SignatureBlock.Separator || line.StartsWith("---------- Message transféré", StringComparison.Ordinal) || QuoteHeader().IsMatch(line))
            {
                break;
            }

            if (!line.StartsWith('>'))
            {
                own.Add(line);
            }
        }

        return Mention().IsMatch(string.Join('\n', own));
    }

    [GeneratedRegex(
        @"\b(ci[- ]joint(e|s|es)?|pi[eè]ces?[- ]jointes?|en\s+pj|pj|(fichier|document|photo|image|doc)s?\s+(ci[- ])?joint(e|s|es)?|en\s+attache|je\s+(te|vous)\s+(le\s+|la\s+|les\s+)?joins|attached|attachments?)\b",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex Mention();

    /// <summary>« Le jeudi 3 décembre 2026 à 10:00, Léa a écrit : » (la suite est citée).</summary>
    [GeneratedRegex(@"^Le .+ a écrit :$", RegexOptions.CultureInvariant)]
    private static partial Regex QuoteHeader();
}
