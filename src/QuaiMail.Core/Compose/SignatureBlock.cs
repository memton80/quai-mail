namespace QuaiMail.Core.Compose;

/// <summary>
/// Signature de texte d'un compte dans le corps d'un message : précédée de la ligne « -- » (tiret, tiret, espace) que les
/// messageries reconnaissent. Placée au-dessus de la citation ; elle suit le compte d'envoi tant qu'elle n'a pas été modifiée.
/// </summary>
public static class SignatureBlock
{
    public const string Separator = "-- ";

    /// <summary>Le bloc à placer dans le corps, vide sans signature.</summary>
    public static string Block(string? signature) =>
        string.IsNullOrWhiteSpace(signature) ? string.Empty : Separator + "\n" + MessageComposer.Normalize(signature).Trim('\n').TrimEnd();

    /// <summary>
    /// Corps avec sa signature : deux lignes vides pour écrire, la signature, puis ce qui est cité ; un texte déjà rempli
    /// (lien mailto:) reste au-dessus.
    /// </summary>
    public static string Add(string body, string? signature)
    {
        var block = Block(signature);
        return block.Length == 0 ? body
            : body.Length == 0 || body.StartsWith("\n\n", StringComparison.Ordinal) ? "\n\n" + block + body
            : body.TrimEnd('\n') + "\n\n" + block;
    }

    /// <summary>
    /// Autre compte d'envoi : sa signature à la place de la précédente. Une signature modifiée à la main reste ; sans
    /// signature précédente, elle n'est ajoutée que si rien n'a encore été écrit.
    /// </summary>
    public static string Change(string body, string? before, string? after)
    {
        var (old, block) = (Block(before), Block(after));
        if (old.Length == 0)
        {
            return string.IsNullOrWhiteSpace(body) || body.StartsWith("\n\n", StringComparison.Ordinal) ? Add(string.IsNullOrWhiteSpace(body) ? string.Empty : body, after) : body;
        }

        var at = IndexOf(body, old);
        if (at < 0)
        {
            return body;
        }

        var rest = body[(at + old.Length)..];
        return block.Length > 0 ? body[..at] + block + rest : body[..at].TrimEnd('\n') + (rest.Length > 0 && !rest.StartsWith("\n\n", StringComparison.Ordinal) ? "\n\n" : string.Empty) + rest;
    }

    /// <summary>Rien d'écrit à part la signature.</summary>
    public static bool IsBlank(string body, string? signature)
    {
        var block = Block(signature);
        var at = block.Length == 0 ? -1 : IndexOf(body, block);
        return string.IsNullOrWhiteSpace(at < 0 ? body : body.Remove(at, block.Length));
    }

    /// <summary>Le bloc, en lignes entières seulement.</summary>
    private static int IndexOf(string body, string block)
    {
        for (var at = body.IndexOf(block, StringComparison.Ordinal); at >= 0; at = body.IndexOf(block, at + 1, StringComparison.Ordinal))
        {
            var end = at + block.Length;
            if ((at == 0 || body[at - 1] == '\n') && (end == body.Length || body[end] == '\n'))
            {
                return at;
            }
        }

        return -1;
    }
}
