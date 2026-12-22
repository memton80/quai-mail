using System.Globalization;
using System.Runtime.InteropServices.WindowsRuntime;
using Microsoft.UI.Text;
using Microsoft.UI.Xaml.Controls;
using QuaiMail.Core.Compose;
using Windows.Graphics.Imaging;
using Windows.Storage.Streams;

namespace QuaiMail.App.Views;

/// <summary>
/// Entre la zone de saisie de Windows (<see cref="RichEditBox"/>) et <see cref="RichText"/> : ne garde que ce que Quai Mail
/// envoie (gras, italique, souligné, listes, images). Une image porte son identifiant et sa largeur dans son texte de
/// remplacement.
/// </summary>
internal sealed class RichTextBridge(RichEditBox box)
{
    private const char ObjectMark = '\uFFFC';

    /// <summary>Largeur d'affichage d'une grande photo, ici et chez le destinataire (l'image elle-même part entière).</summary>
    private const int MaxImageWidth = 560;

    public RichText Read()
    {
        var document = box.Document;
        document.GetText(TextGetOptions.None, out var raw);
        if (raw.EndsWith('\r'))
        {
            raw = raw[..^1];
        }

        var lines = new List<(int Start, int End)>();
        var start = 0;
        foreach (var line in raw.Split('\r', '\v'))
        {
            lines.Add((start, start + line.Length));
            start += line.Length + 1;
        }

        var paragraphs = new RichParagraph[lines.Count];
        Read(document, raw, lines, 0, lines.Count, paragraphs);
        return new RichText(paragraphs);
    }

    /// <summary>
    /// Lit ces lignes : d'un coup si rien n'y est mis en forme, sinon par moitiés. Un long message cité reste ainsi fluide à la
    /// frappe, même avec un mot en gras au début.
    /// </summary>
    private static void Read(RichEditTextDocument document, string raw, List<(int Start, int End)> lines, int from, int to, RichParagraph[] paragraphs)
    {
        var (start, end) = (lines[from].Start, lines[to - 1].End);
        var range = document.GetRange(start, end);
        if (raw.IndexOf(ObjectMark, start, end - start) < 0 && IsPlain(range))
        {
            for (var i = from; i < to; i++)
            {
                paragraphs[i] = new RichParagraph([new RichRun(raw[lines[i].Start..lines[i].End])]);
            }
        }
        else if (to - from == 1)
        {
            var list = range.ParagraphFormat.ListType switch
            {
                MarkerType.Bullet => RichList.Bullet,
                MarkerType.Arabic => RichList.Number,
                _ => RichList.None,
            };
            paragraphs[from] = new RichParagraph([.. Runs(document, raw, start, end)], list);
        }
        else
        {
            var middle = (from + to) / 2;
            Read(document, raw, lines, from, middle, paragraphs);
            Read(document, raw, lines, middle, to, paragraphs);
        }
    }

    private static bool IsPlain(ITextRange range) =>
        range.CharacterFormat is { Bold: FormatEffect.Off, Italic: FormatEffect.Off, Underline: UnderlineType.None } && range.ParagraphFormat.ListType == MarkerType.None;

    private static IEnumerable<RichRun> Runs(RichEditTextDocument document, string raw, int start, int end)
    {
        var at = start;
        while (at < end)
        {
            if (raw[at] == ObjectMark)
            {
                document.GetRange(at, at + 1).GetText(TextGetOptions.UseObjectText, out var name);
                if (ReadImage(name) is { } image)
                {
                    yield return image;
                }

                at++;
                continue;
            }

            var run = document.GetRange(at, at + 1);
            run.Expand(TextRangeUnit.CharacterFormat);
            var stop = Math.Clamp(run.EndPosition, at + 1, end);
            if (raw.IndexOf(ObjectMark, at, stop - at) is var mark and >= 0)
            {
                stop = mark;
            }

            var format = document.GetRange(at, stop).CharacterFormat;
            yield return new RichRun(
                raw[at..stop],
                format.Bold == FormatEffect.On,
                format.Italic == FormatEffect.On,
                format.Underline is not (UnderlineType.None or UnderlineType.Undefined));
            at = stop;
        }
    }

    private static RichRun? ReadImage(string name)
    {
        var parts = name.Trim().Split('#');
        return parts.Length == 2 && RichText.IsOwnImage(parts[0]) && int.TryParse(parts[1], NumberStyles.None, CultureInfo.InvariantCulture, out var width)
            ? new RichRun(string.Empty, Image: parts[0], Width: width)
            : null;
    }

    /// <summary>Montre un texte à la place de l'actuel, curseur au début ; Ctrl+Z ne revient pas en deçà.</summary>
    public async Task ShowAsync(RichText text, Func<string, string?> imagePath)
    {
        var document = box.Document;
        var limit = document.UndoLimit;
        document.UndoLimit = 0;
        document.SetText(TextSetOptions.None, string.Join('\r', text.Paragraphs.Select(p => string.Concat(p.Runs.Select(r => r.Image is null ? r.Text : " ")))));
        _images.ForEach(image => image.Dispose());
        _images.Clear();
        var whole = document.GetRange(0, int.MaxValue);
        whole.CharacterFormat.Bold = FormatEffect.Off;
        whole.CharacterFormat.Italic = FormatEffect.Off;
        whole.CharacterFormat.Underline = UnderlineType.None;
        SetList(whole, RichList.None);

        var images = new List<(int At, RichRun Run)>();
        var start = 0;
        foreach (var paragraph in text.Paragraphs)
        {
            var at = start;
            foreach (var run in paragraph.Runs)
            {
                if (run.Image is not null)
                {
                    images.Add((at, run));
                    at++;
                    continue;
                }

                if (run.Bold || run.Italic || run.Underline)
                {
                    var format = document.GetRange(at, at + run.Text.Length).CharacterFormat;
                    format.Bold = run.Bold ? FormatEffect.On : FormatEffect.Off;
                    format.Italic = run.Italic ? FormatEffect.On : FormatEffect.Off;
                    format.Underline = run.Underline ? UnderlineType.Single : UnderlineType.None;
                }

                at += run.Text.Length;
            }

            if (paragraph.List != RichList.None)
            {
                SetList(document.GetRange(start, at), paragraph.List);
            }

            start = at + 1;
        }

        // De la fin vers le début : les places déjà notées restent justes.
        foreach (var (at, run) in Enumerable.Reverse(images))
        {
            var place = document.GetRange(at, at + 1);
            place.SetText(TextSetOptions.None, string.Empty);
            if (imagePath(run.Image!) is { } path)
            {
                await TryInsertAsync(place, run.Image!, path, run.Width);
            }
        }

        document.Selection.SetRange(0, 0);
        document.UndoLimit = limit;
    }

    /// <summary>Puces ou numéros, avec le retrait habituel ; <see cref="RichList.None"/> les retire.</summary>
    public static void SetList(ITextRange range, RichList list)
    {
        var format = range.ParagraphFormat;
        format.ListType = list switch { RichList.Bullet => MarkerType.Bullet, RichList.Number => MarkerType.Arabic, _ => MarkerType.None };
        if (list == RichList.Number)
        {
            format.ListStyle = MarkerStyle.Period;
            format.ListStart = 1;
        }

        format.SetIndents(list == RichList.None ? 0 : -14, list == RichList.None ? 0 : 24, 0);
    }

    /// <summary>
    /// Images du texte affiché : Windows ne les décode qu'au moment de les dessiner, leurs données doivent rester ouvertes (en
    /// mémoire, pour ne pas bloquer les fichiers du brouillon).
    /// </summary>
    private readonly List<InMemoryRandomAccessStream> _images = [];

    /// <summary>Place une image du brouillon à cet endroit du texte.</summary>
    /// <param name="width">Largeur voulue (0 : la sienne, réduite si elle est très grande).</param>
    /// <returns><c>false</c> si Windows ne sait pas lire cette image.</returns>
    public async Task<bool> TryInsertAsync(ITextRange place, string id, string path, int width = 0)
    {
        var stream = new InMemoryRandomAccessStream();
        BitmapDecoder decoder;
        try
        {
            await stream.WriteAsync((await File.ReadAllBytesAsync(path)).AsBuffer());
            stream.Seek(0);
            decoder = await BitmapDecoder.CreateAsync(stream);
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            // Format inconnu de Windows (l'erreur dépend du décodeur), ou fichier parti.
            stream.Dispose();
            return false;
        }

        _images.Add(stream);
        var shown = width > 0 ? width : (int)Math.Min(decoder.OrientedPixelWidth, MaxImageWidth);
        var height = Math.Max(1, (int)Math.Round(shown * (double)decoder.OrientedPixelHeight / Math.Max(1, decoder.OrientedPixelWidth)));
        stream.Seek(0);
        place.InsertImage(shown, height, 0, VerticalCharacterAlignment.Baseline, string.Create(CultureInfo.InvariantCulture, $"{id}#{shown}"), stream);
        return true;
    }
}
