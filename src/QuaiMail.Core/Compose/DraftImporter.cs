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
        foreach (var attachment in content.Attachments)
        {
            await store.AddAttachmentAsync(draft, attachment.FileName, (stream, ct) => content.WriteAttachmentAsync(attachment.Index, stream, ct), cancellationToken).ConfigureAwait(false);
        }

        return draft;
    }
}
