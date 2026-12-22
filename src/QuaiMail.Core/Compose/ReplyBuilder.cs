using System.Globalization;
using MimeKit;
using QuaiMail.Core.Accounts;
using QuaiMail.Core.Drafts;
using QuaiMail.Core.Reading;

namespace QuaiMail.Core.Compose;

/// <summary>Brouillons préparés à partir d'un mail reçu : réponse, réponse à tous, transfert.</summary>
public static class ReplyBuilder
{
    /// <summary>« Re: objet » (sans empiler les « Re: »).</summary>
    public static string ReplySubject(string subject) => Prefixed("Re: ", subject, ["re:", "ré:", "re :", "ré :", "aw:", "sv:"]);

    /// <summary>« TR: objet » (préfixe français des transferts).</summary>
    public static string ForwardSubject(string subject) => Prefixed("TR: ", subject, ["tr:", "tr :", "fw:", "fwd:"]);

    /// <summary>
    /// Réponse à l'expéditeur (ou à l'adresse de réponse qu'il demande) ; à tous : plus les autres destinataires, sauf
    /// soi. Mail envoyé par soi-même (relance depuis « Envoyés ») : la réponse va à ses destinataires ; s'il n'y en a pas
    /// d'autre (note à soi-même), elle revient à soi. « À » n'est donc jamais vide.
    /// </summary>
    public static Draft Reply(MessageContent original, Account account, bool all)
    {
        var sender = new MailboxAddress(original.FromName, original.FromAddress);
        var to = original.ReplyToAddresses.Any(a => !account.Owns(a.Address)) ? original.ReplyToAddresses.ToList()
            : account.Owns(sender.Address) ? [.. original.ToAddresses]
            : [sender];
        var cc = new List<MailboxAddress>();
        if (all)
        {
            to.AddRange(original.ToAddresses);
            cc.AddRange(original.CcAddresses);
        }

        var recipients = Distinct(to, account, []).ToList();
        return new Draft
        {
            AccountId = account.Id,
            From = AliasOf(original, account),
            Kind = all ? DraftKind.ReplyAll : DraftKind.Reply,
            To = Recipients.Format(recipients.Count > 0 ? recipients : [sender]),
            Cc = Recipients.Format(Distinct(cc, account, to)),
            Subject = ReplySubject(original.Subject),
            Body = "\n\n" + Quote(original),
            InReplyTo = original.MessageId,
            References = Thread(original),
        };
    }

    /// <summary>
    /// Transfert : objet « TR: », en-têtes et contenu du mail d'origine (ses pièces jointes et ses images sont copiées à
    /// part). Mail HTML : gardé à part avec sa mise en forme, nettoyée (<see cref="Draft.Quoted"/>) ; mail en texte : repris
    /// dans le corps, modifiable.
    /// </summary>
    public static Draft Forward(MessageContent original, Account account)
    {
        var header = $"De : {original.From}\n"
            + $"Date : {FormatDate(original.Date)}\n"
            + $"Objet : {original.Subject}\n"
            + $"À : {original.To}"
            + (string.IsNullOrEmpty(original.Cc) ? string.Empty : $"\nCc : {original.Cc}");
        var quoted = string.IsNullOrWhiteSpace(original.Html)
            ? null
            : new QuotedMail(header, HtmlCleaner.CleanForSending(original.Html, original.ContentIds), PlainText(original));
        return new Draft
        {
            AccountId = account.Id,
            From = AliasOf(original, account),
            Kind = DraftKind.Forward,
            Subject = ForwardSubject(original.Subject),
            Body = quoted is null ? "\n\n" + QuotedText(header, PlainText(original)) : string.Empty,
            Quoted = quoted,
            References = Thread(original),
        };
    }

    /// <summary>« ---------- Message transféré ---------- », ses en-têtes, puis son texte.</summary>
    public static string QuotedText(string header, string text) => $"---------- Message transféré ----------\n{header}\n\n{text}";

    /// <summary>Texte du mail : sa version texte, sinon le texte de sa version HTML.</summary>
    public static string PlainText(MessageContent original) =>
        !string.IsNullOrWhiteSpace(original.Text) ? original.Text.Replace("\r\n", "\n", StringComparison.Ordinal).TrimEnd()
        : !string.IsNullOrWhiteSpace(original.Html) ? HtmlText.ToPlainText(original.Html)
        : string.Empty;

    /// <summary>« Le …, … a écrit : » puis chaque ligne précédée de « &gt; ».</summary>
    public static string Quote(MessageContent original)
    {
        var lines = PlainText(original).Split('\n').Select(line => line.StartsWith('>') ? ">" + line : "> " + line);
        return $"Le {FormatDate(original.Date)}, {original.From} a écrit :\n" + string.Join('\n', lines);
    }

    private static string FormatDate(DateTimeOffset date) =>
        date.ToLocalTime().ToString("dddd d MMMM yyyy 'à' HH:mm", CultureInfo.GetCultureInfo("fr-FR"));

    internal static List<string> Thread(MessageContent original)
    {
        var references = original.References.ToList();
        if (original.MessageId is { Length: > 0 } id && !references.Contains(id))
        {
            references.Add(id);
        }

        return references;
    }

    /// <summary>Alias auquel le mail était adressé (ou depuis lequel il a été écrit) : la suite de l'échange part de lui.</summary>
    internal static string? AliasOf(MessageContent original, Account account)
    {
        var used = original.ToAddresses.Concat(original.CcAddresses).Select(a => a.Address).Prepend(original.FromAddress).Where(account.Owns).ToList();
        return used.Count == 0 || used.Contains(account.Address, StringComparer.OrdinalIgnoreCase) ? null : account.WritingFrom(used[0]).Address;
    }

    /// <summary>Sans doublon, et sans les adresses du compte lui-même.</summary>
    private static IEnumerable<MailboxAddress> Distinct(IEnumerable<MailboxAddress> addresses, Account account, IEnumerable<MailboxAddress> already)
    {
        var seen = new HashSet<string>(already.Select(a => a.Address).Concat(account.Senders.Select(s => s.Address)), StringComparer.OrdinalIgnoreCase);
        return addresses.Where(a => !string.IsNullOrWhiteSpace(a.Address) && seen.Add(a.Address));
    }

    private static string Prefixed(string prefix, string subject, string[] known)
    {
        var trimmed = (subject ?? string.Empty).Trim();
        return known.Any(k => trimmed.StartsWith(k, StringComparison.OrdinalIgnoreCase)) ? trimmed : prefix + trimmed;
    }
}
