namespace QuaiMail.Core.Reading;

/// <summary>
/// Page de lecture d'un mail : le gabarit <c>Assets/Mail/reader.html</c> (aucun style, aucun script, politique CSP
/// stricte) dans lequel le corps nettoyé remplace le marqueur. Si l'utilisateur a demandé les images distantes, la
/// politique les autorise, et rien d'autre.
/// </summary>
public static class ReaderPage
{
    public const string BodyMarker = "<!-- QUAI_MAIL_BODY -->";

    /// <summary>Source des images dans la politique CSP du gabarit (stricte : rien de distant).</summary>
    public const string StrictImageSource = "img-src data: https://reader.quaimail.example https://message.quaimail.example;";

    /// <summary>Même politique, images distantes en plus (après « Afficher les images »).</summary>
    public const string RemoteImageSource = "img-src data: https://reader.quaimail.example https://message.quaimail.example https: http:;";

    /// <summary>Tailles de texte proposées, en pour cent (une classe chacune dans <c>mail.css</c>).</summary>
    public static IReadOnlyList<int> TextSizes { get; } = [80, 90, 100, 110, 125, 150, 175, 200];

    private const string BodyClass = "<main class=\"mail-body\">";

    private const string PageTag = "<html lang=\"fr\">";

    /// <summary>En-tête du mail pour l'impression (cachée à l'écran, où il est déjà montré hors de la page) : tout y est du texte.</summary>
    public static string PrintHeader(string subject, IEnumerable<string?> lines)
    {
        static string Text(string text) => System.Net.WebUtility.HtmlEncode(text);
        ArgumentNullException.ThrowIfNull(lines);
        return $"<div class=\"mail-print\"><div class=\"mail-print-subject\">{Text(subject)}</div>"
            + string.Concat(lines.Where(l => !string.IsNullOrEmpty(l)).Select(l => $"<div>{Text(l!)}</div>")) + "</div>\n";
    }

    /// <param name="textSize">L'une des <see cref="TextSizes"/>.</param>
    /// <param name="printHeader">Voir <see cref="PrintHeader"/>.</param>
    /// <param name="ownColors">Le mail choisit ses couleurs : la page reste claire, même dans le thème sombre.</param>
    /// <exception cref="InvalidOperationException">Gabarit sans marqueur ou sans la politique attendue : rien n'est affiché.</exception>
    public static string Build(string template, string cleanedBody, bool allowRemoteImages, int textSize = 100, string printHeader = "", bool ownColors = false)
    {
        ArgumentNullException.ThrowIfNull(template);
        if (!template.Contains(BodyMarker, StringComparison.Ordinal) || !template.Contains(StrictImageSource, StringComparison.Ordinal))
        {
            throw new InvalidOperationException("Gabarit de lecture inattendu : marqueur ou politique CSP absents.");
        }

        var page = allowRemoteImages ? template.Replace(StrictImageSource, RemoteImageSource, StringComparison.Ordinal) : template;
        if (textSize != 100 && TextSizes.Contains(textSize))
        {
            page = page.Replace(BodyClass, $"<main class=\"mail-body mail-text-{textSize}\">", StringComparison.Ordinal);
        }

        if (ownColors)
        {
            page = page.Replace(PageTag, "<html lang=\"fr\" class=\"mail-own-colors\">", StringComparison.Ordinal);
        }

        return page.Replace(BodyMarker, printHeader + cleanedBody, StringComparison.Ordinal);
    }
}
