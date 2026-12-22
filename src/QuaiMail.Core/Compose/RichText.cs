using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;
using AngleSharp.Dom;
using AngleSharp.Html.Parser;

namespace QuaiMail.Core.Compose;

/// <summary>Morceau de texte d'une même mise en forme, ou une image du brouillon.</summary>
/// <param name="Image">Identifiant de l'image (<c>cid:</c>) ; le texte est alors vide.</param>
/// <param name="Width">Largeur d'affichage de l'image, en pixels (0 : la sienne).</param>
public sealed record RichRun(string Text, bool Bold = false, bool Italic = false, bool Underline = false, string? Image = null, int Width = 0)
{
    internal bool IsPlain => this is { Bold: false, Italic: false, Underline: false, Image: null };

    internal bool SameFormat(RichRun other) => Image is null && other.Image is null && (Bold, Italic, Underline) == (other.Bold, other.Italic, other.Underline);
}

public enum RichList
{
    None,
    Bullet,
    Number,
}

/// <summary>Une ligne du message.</summary>
public sealed record RichParagraph(IReadOnlyList<RichRun> Runs, RichList List = RichList.None)
{
    internal string Text => string.Concat(Runs.Select(r => r.Image is null ? r.Text : "[image]"));
}

/// <summary>
/// Texte d'un message avec sa mise en forme : gras, italique, souligné, listes et images, rien d'autre. Sert de pont entre la
/// zone de saisie, le brouillon (HTML) et la version texte, qui suit toujours ligne à ligne.
/// </summary>
public sealed partial class RichText
{
    private const string ImageDomain = "@image.quaimail";

    public RichText(IEnumerable<RichParagraph> paragraphs)
    {
        ArgumentNullException.ThrowIfNull(paragraphs);
        Paragraphs = [.. paragraphs.Select(p => p with { Runs = Merge(p.Runs) })];
    }

    public static RichText Empty { get; } = FromPlainText(string.Empty);

    public IReadOnlyList<RichParagraph> Paragraphs { get; }

    /// <summary>Aucune mise en forme : le message part en texte brut, comme avant.</summary>
    public bool IsPlain => Paragraphs.All(p => p.List == RichList.None && p.Runs.All(r => r.IsPlain));

    /// <summary>Identifiant d'une image placée dans le texte par l'utilisateur.</summary>
    public static string NewImageId() => Guid.NewGuid().ToString("N") + ImageDomain;

    /// <summary>Image placée ici par l'utilisateur, et non image d'un mail transféré.</summary>
    public static bool IsOwnImage(string? contentId) => contentId?.EndsWith(ImageDomain, StringComparison.Ordinal) == true;

    public static RichText FromPlainText(string? text) =>
        new(MessageComposer.Normalize(text).Split('\n').Select(line => new RichParagraph(line.Length == 0 ? [] : [new RichRun(line)])));

    public string ToPlainText() => string.Join('\n', Lines());

    /// <summary>
    /// Le texte vient d'être changé ailleurs que dans la zone de saisie (signature d'un autre compte…) : les lignes inchangées
    /// du début et de la fin gardent leur mise en forme, celles du milieu sont en texte simple.
    /// </summary>
    public RichText WithPlainText(string? text)
    {
        var before = Lines();
        var after = MessageComposer.Normalize(text).Split('\n');
        var start = 0;
        while (start < before.Count && start < after.Length && before[start] == after[start])
        {
            start++;
        }

        var end = 0;
        while (end < before.Count - start && end < after.Length - start && before[^(end + 1)] == after[^(end + 1)])
        {
            end++;
        }

        return new RichText([
            .. Paragraphs.Take(start),
            .. after[start..(after.Length - end)].Select(line => new RichParagraph(line.Length == 0 ? [] : [new RichRun(line)])),
            .. Paragraphs.Skip(before.Count - end)]);
    }

    /// <summary>Une ligne de texte par paragraphe ; les listes ont leurs puces et leurs numéros.</summary>
    private List<string> Lines()
    {
        var lines = new List<string>();
        var number = 0;
        foreach (var paragraph in Paragraphs)
        {
            number = paragraph.List == RichList.Number ? number + 1 : 0;
            lines.Add(paragraph.List switch
            {
                RichList.Bullet => "• ",
                RichList.Number => number.ToString(CultureInfo.InvariantCulture) + ". ",
                _ => string.Empty,
            } + paragraph.Text);
        }

        return lines;
    }

    /// <summary>Fragment HTML sobre (aucun style) : un <c>div</c> par ligne, <c>ul</c> et <c>ol</c>, liens cliquables.</summary>
    public string ToHtml()
    {
        var html = new StringBuilder();
        var list = RichList.None;
        foreach (var paragraph in Paragraphs)
        {
            if (paragraph.List != list)
            {
                CloseList();
                list = paragraph.List;
                html.Append(list switch { RichList.Bullet => "<ul>\n", RichList.Number => "<ol>\n", _ => string.Empty });
            }

            var tag = list == RichList.None ? "div" : "li";
            html.Append('<').Append(tag).Append('>');
            if (paragraph.Runs.Count == 0)
            {
                html.Append("<br>");
            }

            var afterSpace = true;
            foreach (var run in paragraph.Runs)
            {
                AppendRun(html, run, ref afterSpace);
            }

            html.Append("</").Append(tag).Append(">\n");
        }

        CloseList();
        return html.ToString();

        void CloseList() => html.Append(list switch { RichList.Bullet => "</ul>\n", RichList.Number => "</ol>\n", _ => string.Empty });
    }

    private static void AppendRun(StringBuilder html, RichRun run, ref bool afterSpace)
    {
        if (run.Image is { } image)
        {
            html.Append(CultureInfo.InvariantCulture, $"<img src=\"cid:{Encode(image)}\"{(run.Width > 0 ? $" width=\"{run.Width}\"" : string.Empty)} alt=\"\">");
            afterSpace = false;
            return;
        }

        html.Append(run.Bold ? "<b>" : string.Empty).Append(run.Italic ? "<i>" : string.Empty).Append(run.Underline ? "<u>" : string.Empty);
        var at = 0;
        foreach (Match link in Links().Matches(run.Text))
        {
            AppendText(html, run.Text[at..link.Index], ref afterSpace);
            html.Append(CultureInfo.InvariantCulture, $"<a href=\"{Encode(link.Value)}\">{Encode(link.Value)}</a>");
            afterSpace = false;
            at = link.Index + link.Length;
        }

        AppendText(html, run.Text[at..], ref afterSpace);
        html.Append(run.Underline ? "</u>" : string.Empty).Append(run.Italic ? "</i>" : string.Empty).Append(run.Bold ? "</b>" : string.Empty);
    }

    /// <summary>Texte protégé ; plusieurs espaces de suite restent plusieurs espaces.</summary>
    private static void AppendText(StringBuilder html, string text, ref bool afterSpace)
    {
        foreach (var c in text.Replace("\t", "    ", StringComparison.Ordinal))
        {
            html.Append(c == ' ' && afterSpace ? "&nbsp;" : Encode(c.ToString()));
            afterSpace = c == ' ' && !afterSpace;
        }
    }

    private static string Encode(string text) =>
        text.Replace("&", "&amp;", StringComparison.Ordinal).Replace("<", "&lt;", StringComparison.Ordinal).Replace(">", "&gt;", StringComparison.Ordinal).Replace("\"", "&quot;", StringComparison.Ordinal);

    /// <summary>
    /// Relit le HTML d'un brouillon : le sien, ou celui d'un autre logiciel réduit à ce que Quai Mail sait écrire (le texte est
    /// toujours gardé en entier).
    /// </summary>
    public static RichText FromHtml(string html)
    {
        var document = new HtmlParser().ParseDocument(html);
        var reader = new HtmlReader();
        reader.Walk(document.Body ?? (INode)document, new RichRun(string.Empty), RichList.None);
        return new RichText(reader.Finish());
    }

    private static List<RichRun> Merge(IReadOnlyList<RichRun> runs)
    {
        var merged = new List<RichRun>();
        foreach (var run in runs.Where(r => r.Image is not null || r.Text.Length > 0))
        {
            if (merged.Count > 0 && merged[^1].SameFormat(run))
            {
                merged[^1] = merged[^1] with { Text = merged[^1].Text + run.Text };
            }
            else
            {
                merged.Add(run);
            }
        }

        return merged;
    }

    [GeneratedRegex(@"\bhttps?://[^\s<>""]*[^\s<>"".,;:!?')\]}»]", RegexOptions.IgnoreCase)]
    private static partial Regex Links();

    private sealed class HtmlReader
    {
        private static readonly HashSet<string> Blocks = new(StringComparer.OrdinalIgnoreCase)
        {
            "p", "div", "li", "tr", "h1", "h2", "h3", "h4", "h5", "h6", "blockquote", "pre", "table", "ul", "ol", "section", "article", "header", "footer", "hr", "body",
        };

        private readonly List<RichParagraph> _paragraphs = [];
        private readonly List<RichRun> _runs = [];
        private RichList _list;

        public List<RichParagraph> Finish()
        {
            End();
            return _paragraphs.Count > 0 ? _paragraphs : [new RichParagraph([])];
        }

        public void Walk(INode node, RichRun style, RichList list)
        {
            foreach (var child in node.ChildNodes)
            {
                switch (child)
                {
                    case IText text:
                        Append(text.Data, style);
                        break;
                    case IElement { LocalName: "script" or "style" or "head" or "title" }:
                        break;
                    case IElement { LocalName: "br" }:
                        Break();
                        break;
                    case IElement { LocalName: "img" } image when image.GetAttribute("src") is { } source && source.StartsWith("cid:", StringComparison.OrdinalIgnoreCase):
                        _runs.Add(new RichRun(string.Empty, Image: Uri.UnescapeDataString(source[4..]), Width: int.TryParse(image.GetAttribute("width"), NumberStyles.None, CultureInfo.InvariantCulture, out var width) ? width : 0));
                        break;
                    case IElement element:
                        Enter(element, style, list);
                        break;
                }
            }
        }

        private void Enter(IElement element, RichRun style, RichList list)
        {
            var name = element.LocalName;
            var css = element.GetAttribute("style") ?? string.Empty;
            bool Css(string property, params string[] values) =>
                css.Split(';').Select(d => d.Split(':', 2)).Any(d => d.Length == 2 && d[0].Trim().StartsWith(property, StringComparison.OrdinalIgnoreCase) && values.Any(v => d[1].Contains(v, StringComparison.OrdinalIgnoreCase)));
            var inner = style with
            {
                Bold = style.Bold || name is "b" or "strong" or "h1" or "h2" or "h3" or "h4" or "h5" or "h6" or "th" || Css("font-weight", "bold", "600", "700", "800", "900"),
                Italic = style.Italic || name is "i" or "em" || Css("font-style", "italic"),
                Underline = style.Underline || name is "u" || Css("text-decoration", "underline"),
            };
            var block = Blocks.Contains(name);
            if (block)
            {
                End();
            }

            if (name == "li")
            {
                _list = list == RichList.None ? RichList.Bullet : list;
            }

            Walk(element, inner, name switch { "ul" => RichList.Bullet, "ol" => RichList.Number, _ => list });
            if (name == "a" && element.GetAttribute("href") is { } href && href.StartsWith("http", StringComparison.OrdinalIgnoreCase) && !element.TextContent.Contains(href, StringComparison.OrdinalIgnoreCase))
            {
                _runs.Add(inner with { Text = $" <{href}>" });
            }

            if (name == "li" && _runs.Count == 0 && element.TextContent.Trim().Length == 0 && _list != RichList.None)
            {
                Break();
            }

            if (block)
            {
                End();
            }
        }

        /// <summary>Espaces du HTML réunis ; ceux qui sont insécables ont été voulus.</summary>
        private void Append(string data, RichRun style)
        {
            var text = Spaces().Replace(data, " ");
            var last = _runs.Count > 0 ? _runs[^1] : null;
            if (text.StartsWith(' ') && (last is null || (last.Image is null && last.Text.EndsWith(' '))))
            {
                text = text[1..];
            }

            if (text.Length > 0)
            {
                _runs.Add(style with { Text = text.Replace('\u00A0', ' ') });
            }
        }

        /// <summary>Fin d'un bloc : la ligne en cours, s'il y en a une.</summary>
        private void End()
        {
            if (_runs.Count > 0)
            {
                Break();
            }

            _list = RichList.None;
        }

        private void Break()
        {
            _paragraphs.Add(new RichParagraph([.. _runs], _list));
            _runs.Clear();
        }
    }

    [GeneratedRegex(@"[ \t\r\n\f]+")]
    private static partial Regex Spaces();
}
