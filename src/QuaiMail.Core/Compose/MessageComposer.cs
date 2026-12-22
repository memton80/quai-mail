using MimeKit;
using MimeKit.Utils;
using QuaiMail.Core.Accounts;
using QuaiMail.Core.Drafts;

namespace QuaiMail.Core.Compose;

/// <summary>
/// Le mail MIME d'un brouillon (envoi, copie dans Brouillons) : texte brut UTF-8, pièces jointes copiées ; texte mis en forme
/// ou transfert : une version HTML en plus, avec ses images jointes. Aucun style ajouté par Quai Mail.
/// </summary>
public static class MessageComposer
{
    /// <param name="forSending">Vrai pour l'envoi : au moins un destinataire, et toutes les adresses valides.</param>
    /// <exception cref="InvalidRecipientsException">Adresses invalides, ou aucun destinataire pour un envoi.</exception>
    public static MimeMessage Build(Account account, Draft draft, DraftStore store, bool forSending)
    {
        var to = Recipients.Parse(draft.To, out var invalidTo);
        var cc = Recipients.Parse(draft.Cc, out var invalidCc);
        var bcc = Recipients.Parse(draft.Bcc, out var invalidBcc);
        var invalid = invalidTo.Concat(invalidCc).Concat(invalidBcc).ToList();
        if (forSending && (invalid.Count > 0 || to.Count + cc.Count + bcc.Count == 0))
        {
            throw new InvalidRecipientsException(invalid);
        }

        var message = new MimeMessage();
        message.From.Add(new MailboxAddress(account.DisplayName, account.Address));
        message.To.AddRange(to);
        message.Cc.AddRange(cc);
        message.Bcc.AddRange(bcc);
        message.Subject = draft.Subject.Trim();
        message.Date = DateTimeOffset.Now;
        message.MessageId = MimeUtils.GenerateMessageId(MailAddressRules.TryGetDomain(account.Address, out var domain) ? domain : "quaimail.invalid");
        if (draft.InReplyTo is { Length: > 0 } inReplyTo)
        {
            message.InReplyTo = inReplyTo;
        }

        foreach (var reference in draft.References)
        {
            message.References.Add(reference);
        }

        var builder = new BodyBuilder { TextBody = Lines(draft.Body) };
        if (draft.Quoted is { } quoted)
        {
            builder.TextBody = Lines((draft.Body.TrimEnd() + "\n\n" + ReplyBuilder.QuotedText(quoted.Header, quoted.Text)).TrimStart('\n'));
            builder.HtmlBody = Page((draft.BodyHtml ?? Fragment(draft.Body.TrimEnd())) + "<hr>" + Fragment(quoted.Header) + $"<div>{quoted.Html}</div>");
        }
        else if (draft.BodyHtml is { } formatted)
        {
            builder.HtmlBody = Page(formatted);
        }

        foreach (var attachment in draft.Attachments)
        {
            if (RichText.IsOwnImage(attachment.ContentId) && draft.BodyHtml?.Contains("cid:" + attachment.ContentId, StringComparison.Ordinal) != true)
            {
                // Image retirée du texte depuis : elle ne part pas.
                continue;
            }

            var path = store.AttachmentPath(draft, attachment) ?? throw new InvalidOperationException("Pièce jointe introuvable.");
            if (attachment.ContentId is not { } id)
            {
                builder.Attachments.Add(attachment.FileName, File.ReadAllBytes(path));
            }
            else if (builder.HtmlBody is not null)
            {
                builder.LinkedResources.Add(attachment.FileName, File.ReadAllBytes(path)).ContentId = id;
            }
        }

        message.Body = draft.Calendar is { } calendar ? WithCalendar(builder.ToMessageBody(), calendar) : builder.ToMessageBody();
        return message;
    }

    /// <summary>Réponse à une invitation : une version « agenda » du message, à côté du texte (RFC 6047).</summary>
    private static MimeEntity WithCalendar(MimeEntity body, string calendar)
    {
        var answer = new TextPart("calendar") { Text = calendar };
        answer.ContentType.Parameters.Add("method", "REPLY");
        if (body is Multipart { ContentType.MediaSubtype: "mixed", Count: > 0 } mixed)
        {
            mixed[0] = Alternative(mixed[0]);
            return mixed;
        }

        return Alternative(body);

        MultipartAlternative Alternative(MimeEntity text)
        {
            var versions = text as MultipartAlternative ?? new MultipartAlternative { text };
            versions.Add(answer);
            return versions;
        }
    }

    /// <summary>Retours à la ligne d'un texte saisi, ramenés à « \n » (les champs de Windows ne mettent qu'un « \r »).</summary>
    public static string Normalize(string? text) =>
        (text ?? string.Empty).Replace("\r\n", "\n", StringComparison.Ordinal).Replace('\r', '\n');

    private static string Lines(string text) => Normalize(text).Replace("\n", "\r\n", StringComparison.Ordinal);

    private static string Page(string body) => $"<!DOCTYPE html>\r\n<html>\r\n<head><meta charset=\"utf-8\"></head>\r\n<body>\r\n{body}\r\n</body>\r\n</html>\r\n";

    /// <summary>Texte brut en HTML : caractères spéciaux protégés, lignes gardées, liens cliquables.</summary>
    private static string Fragment(string text) =>
        text.Length == 0 ? string.Empty : $"<div>{new MimeKit.Text.TextToHtml { OutputHtmlFragment = true }.Convert(text)}</div>";
}

/// <summary>Destinataires manquants ou invalides : rien n'est envoyé.</summary>
public sealed class InvalidRecipientsException(IReadOnlyList<string> invalid)
    : Exception(invalid.Count == 0 ? "Aucun destinataire." : "Adresses invalides : " + string.Join(", ", invalid))
{
    /// <summary>Morceaux saisis qui ne sont pas des adresses (vide : il n'y a simplement aucun destinataire).</summary>
    public IReadOnlyList<string> Invalid { get; } = invalid;
}
