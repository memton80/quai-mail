using System.Text.Json.Serialization;
using QuaiMail.Core.Contacts;
using QuaiMail.Core.Mail;

namespace QuaiMail.Core.Rules;

/// <summary>
/// Règle de tri d'un compte : ce que contient l'expéditeur ou l'objet, et ce qu'il faut en faire. Appliquée par Quai Mail aux
/// nouveaux mails de la boîte de réception. Aucune règle ne supprime.
/// </summary>
public sealed record MailRule
{
    public string Id { get; init; } = Guid.NewGuid().ToString("N");

    public required string AccountId { get; init; }

    /// <summary>Le nom ou l'adresse de l'expéditeur contient ce texte (vide : peu importe).</summary>
    public string From { get; init; } = string.Empty;

    /// <summary>L'objet contient ce texte (vide : peu importe).</summary>
    public string Subject { get; init; } = string.Empty;

    /// <summary>Dossier où ranger le mail (<c>null</c> : il reste en boîte de réception).</summary>
    public string? TargetFolder { get; init; }

    public bool MarkRead { get; init; }

    public bool Flag { get; init; }

    /// <summary>Au moins une condition et une action : une règle vide viserait tous les mails.</summary>
    [JsonIgnore]
    public bool IsValid => (!string.IsNullOrWhiteSpace(From) || !string.IsNullOrWhiteSpace(Subject)) && (!string.IsNullOrEmpty(TargetFolder) || MarkRead || Flag);

    /// <summary>Toutes les conditions données, sans tenir compte des accents ni des majuscules.</summary>
    public bool Matches(MessageHeader header)
    {
        ArgumentNullException.ThrowIfNull(header);
        return IsValid && Has($"{header.FromName} {header.FromAddress}", From) && Has(header.Subject, Subject);
    }

    private static bool Has(string text, string? part) =>
        string.IsNullOrWhiteSpace(part) || ContactBook.Fold(text).Contains(ContactBook.Fold(part.Trim()), StringComparison.Ordinal);
}

/// <summary>Dernier mail de la boîte de réception déjà vu par les règles.</summary>
public sealed record InboxMark(uint UidValidity, uint Uid);

/// <summary>Contenu de <c>rules.json</c>.</summary>
public sealed class MailRuleList
{
    public List<MailRule> Rules { get; set; } = [];

    /// <summary>Par compte : les règles ne visent que les mails arrivés après.</summary>
    public Dictionary<string, InboxMark> Marks { get; set; } = [];
}
