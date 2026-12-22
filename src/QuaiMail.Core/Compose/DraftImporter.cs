using QuaiMail.Core.Accounts;
using QuaiMail.Core.Drafts;
using QuaiMail.Core.Reading;

namespace QuaiMail.Core.Compose;

/// <summary>
/// Brouillon repris du dossier Brouillons du serveur, écrit dans Quai Mail sur un autre ordinateur ou dans un autre
/// logiciel : destinataires (Cci compris), objet, texte, fil et pièces jointes. Il garde le lien avec sa copie du serveur :
/// la suite la remplace, l'envoi ou « Supprimer » la retire.
/// </summary>
public static class DraftImporter
{
    public static async Task<Draft> FromMessageAsync(MessageContent content, Account account, string folder, DraftStore store, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(content);
        ArgumentNullException.ThrowIfNull(account);
        ArgumentNullException.ThrowIfNull(store);
        var draft = new Draft
        {
            AccountId = account.Id,
            Kind = content.InReplyTo is null ? DraftKind.New : DraftKind.Reply,
            To = Recipients.Format(content.ToAddresses),
            Cc = Recipients.Format(content.CcAddresses),
            Bcc = Recipients.Format(content.BccAddresses),
            Subject = content.Subject,
            Body = ReplyBuilder.PlainText(content),
            InReplyTo = content.InReplyTo,
            References = [.. content.References],
            ServerFolder = folder,
            ServerUid = content.Uid,
        };
        if (!string.IsNullOrWhiteSpace(content.Html))
        {
            await ImportFormatAsync(content, draft, store, cancellationToken).ConfigureAwait(false);
        }

        foreach (var attachment in content.Attachments)
        {
            await store.AddAttachmentAsync(draft, attachment.FileName, (stream, ct) => content.WriteAttachmentAsync(attachment.Index, stream, ct), cancellationToken).ConfigureAwait(false);
        }

        return draft;
    }

    /// <summary>Mise en forme que Quai Mail sait écrire (gras, listes, images) ; le reste est gardé en texte.</summary>
    private static async Task ImportFormatAsync(MessageContent content, Draft draft, DraftStore store, CancellationToken cancellationToken)
    {
        var text = RichText.FromHtml(HtmlCleaner.CleanForSending(content.Html!, content.ContentIds));
        if (text.IsPlain)
        {
            return;
        }

        // Images : copiées sous un nouvel identifiant, celui des images écrites ici.
        var ids = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        foreach (var id in text.Paragraphs.SelectMany(p => p.Runs).Select(r => r.Image).OfType<string>().Distinct(StringComparer.OrdinalIgnoreCase))
        {
            if (await content.GetImageAsync(id, cancellationToken).ConfigureAwait(false) is { } image)
            {
                ids[id] = RichText.NewImageId();
                await store.AddAttachmentAsync(draft, AttachmentRules.AttachmentFileName("image", image.ContentType), (stream, ct) => stream.WriteAsync(image.Data, ct).AsTask(), cancellationToken, ids[id]).ConfigureAwait(false);
            }
        }

        text = new RichText(text.Paragraphs.Select(p => p with { Runs = [.. p.Runs.Where(r => r.Image is null || ids.ContainsKey(r.Image)).Select(r => r.Image is null ? r : r with { Image = ids[r.Image] })] }));
        draft.Body = text.ToPlainText();
        draft.BodyHtml = text.IsPlain ? null : text.ToHtml();
    }
}
