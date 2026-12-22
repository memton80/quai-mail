using MimeKit;
using QuaiMail.Core.Cache;
using QuaiMail.Core.Compose;

namespace QuaiMail.Core.Contacts;

/// <summary>Un destinataire proposé pendant la saisie.</summary>
/// <param name="Result">Champ complet une fois ce destinataire choisi : ceux déjà saisis, puis lui.</param>
public sealed record RecipientSuggestion(string Name, string Address, string Result)
{
    /// <summary>Texte du champ quand la proposition est choisie au clavier.</summary>
    public override string ToString() => Result;
}

/// <summary>
/// Complétion des champs À, Cc et Cci : ce qui suit la dernière virgule est cherché dans le carnet d'adresses, puis parmi
/// les expéditeurs des mails reçus (hors indésirables et corbeille).
/// </summary>
public sealed class RecipientSuggestions(ContactBook contacts, MailCache? cache)
{
    private const int Limit = 8;

    /// <summary>Adresses d'où l'on n'attend pas de réponse : jamais proposées.</summary>
    private static readonly string[] Automatic = ["noreply", "no-reply", "no_reply", "donotreply", "do-not-reply", "ne-pas-repondre", "nepasrepondre", "mailer-daemon", "postmaster", "bounce"];

    public IReadOnlyList<RecipientSuggestion> For(string? field)
    {
        var (before, typed) = Recipients.SplitLast(field ?? string.Empty);
        if (typed.Length < 2)
        {
            return [];
        }

        var already = Recipients.Parse(before, out _).Select(a => a.Address).ToHashSet(StringComparer.OrdinalIgnoreCase);
        var found = contacts.Find(typed, Limit).Select(c => (c.Name, c.Address)).ToList();
        if (found.Count < Limit && cache is not null)
        {
            found.AddRange(cache.FindSenders(typed, Limit * 2)
                .Where(s => !Automatic.Any(a => s.Address.StartsWith(a, StringComparison.OrdinalIgnoreCase)))
                .Where(s => found.All(f => !string.Equals(f.Address, s.Address, StringComparison.OrdinalIgnoreCase))));
        }

        return [.. found
            .Where(f => !already.Contains(f.Address))
            .Take(Limit)
            .Select(f => new RecipientSuggestion(
                f.Name.Length > 0 ? f.Name : f.Address,
                f.Name.Length > 0 ? f.Address : string.Empty,
                (before.Length > 0 ? before + ", " : string.Empty) + Recipients.Format([new MailboxAddress(f.Name, f.Address)]) + ", "))];
    }
}
