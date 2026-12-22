namespace QuaiMail.Core.Mail;

/// <summary>Une recherche : des mots, et des filtres (expéditeur, dates, pièce jointe). Tout ce qui est rempli doit être vrai.</summary>
public sealed record MailSearch
{
    /// <summary>Mots cherchés (objet, expéditeur, texte) : tous doivent y être.</summary>
    public string Text { get; init; } = string.Empty;

    /// <summary>Nom ou adresse de l'expéditeur, même en partie.</summary>
    public string From { get; init; } = string.Empty;

    /// <summary>À partir de ce jour (compris).</summary>
    public DateOnly? Since { get; init; }

    /// <summary>Jusqu'à ce jour (compris).</summary>
    public DateOnly? Until { get; init; }

    public bool WithAttachment { get; init; }

    public bool HasFilters => !string.IsNullOrWhiteSpace(From) || Since is not null || Until is not null || WithAttachment;

    /// <summary>Rien à chercher.</summary>
    public bool IsEmpty => string.IsNullOrWhiteSpace(Text) && !HasFilters;

    /// <summary>Premier instant accepté (minuit, heure de l'ordinateur).</summary>
    internal DateTimeOffset? Start => Since is { } day ? Midnight(day) : null;

    /// <summary>Premier instant refusé : minuit du lendemain du dernier jour.</summary>
    internal DateTimeOffset? End => Until is { } day && day < DateOnly.MaxValue ? Midnight(day.AddDays(1)) : null;

    /// <summary>
    /// Dates et pièce jointe, vérifiées sur l'en-tête : un serveur compare des jours sans tenir compte du fuseau horaire, et
    /// aucun ne sait chercher les pièces jointes.
    /// </summary>
    internal bool Accepts(MessageHeader header) =>
        (Start is not { } start || header.Date >= start)
        && (End is not { } end || header.Date < end)
        && (!WithAttachment || header.HasAttachments);

    /// <summary>Mots d'un texte, sans caractères qui auraient un sens pour la recherche.</summary>
    internal static IReadOnlyList<string> Words(string? text) =>
        [.. (text ?? string.Empty)
            .Split((char[])[' ', '\t', '\n', '\r'], StringSplitOptions.RemoveEmptyEntries)
            .Select(term => term.Trim('"', '*', '(', ')', '^', ':'))
            .Where(term => term.Length > 0)
            .Take(10)];

    private static DateTimeOffset Midnight(DateOnly day) => new(day.ToDateTime(TimeOnly.MinValue, DateTimeKind.Local));
}
