using MailKit;
using QuaiMail.Core.Reading;

namespace QuaiMail.Core.Mail;

/// <summary>
/// Pièces jointes d'un mail d'après sa structure (<c>BODYSTRUCTURE</c>), sans le télécharger : mêmes règles que la lecture
/// (<see cref="MessageParts"/>), PDF et photos envoyés « dans le corps » compris.
/// </summary>
internal static class BodyStructures
{
    public static bool HasAttachments(BodyPart? body) => HasAttachments(body, related: false);

    private static bool HasAttachments(BodyPart? body, bool related)
    {
        switch (body)
        {
            case BodyPartMultipart multipart:
                return multipart.BodyParts.Any(p => HasAttachments(p, multipart.ContentType.IsMimeType("multipart", "related")));
            case BodyPartMessage:
                return true;
            case BodyPartBasic part:
                if (MessageParts.IsTechnical(part.ContentType) || MessageParts.IsSignature(part.ContentType))
                {
                    return false;
                }

                // Texte sans nom : le corps lui-même. Image citée par le corps (multipart/related) : montrée dedans.
                var shown = part.ContentType.IsMimeType("text", "*")
                    ? string.IsNullOrEmpty(part.FileName)
                    : related && part.ContentType.IsMimeType("image", "*") && !string.IsNullOrEmpty(part.ContentId);
                return part.IsAttachment || !shown;
            default:
                return false;
        }
    }
}
