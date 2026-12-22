using QuaiMail.Core.Accounts;
using QuaiMail.Core.Cache;
using QuaiMail.Core.Mail;

namespace QuaiMail.Core.Reading;

/// <summary>
/// Mail à ouvrir : relu depuis le cache s'il a déjà été lu, sans connexion (le contenu d'un mail ne change jamais pour un
/// même UID), sinon demandé au serveur puis gardé.
/// </summary>
public sealed class MessageLoader(IMailService mail, MailCache? cache)
{
    public async Task<MessageContent> LoadAsync(Account account, string folder, uint uid, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(account);
        if (cache is not null && await Task.Run(() => FromCache(account.Id, folder, uid), cancellationToken) is { } kept)
        {
            return kept;
        }

        var content = await mail.GetMessageAsync(account, folder, uid, cancellationToken);
        if (cache is not null)
        {
            await Task.Run(() => KeepAsync(account.Id, folder, content), CancellationToken.None);
        }

        return content;
    }

    private MessageContent? FromCache(string accountId, string folder, uint uid)
    {
        if (cache!.GetContent(accountId, folder, uid) is not { } mime)
        {
            return null;
        }

        try
        {
            return MessageContent.FromMime(uid, MimeKit.MimeMessage.Load(new MemoryStream(mime)));
        }
        catch (FormatException)
        {
            // Copie abîmée : le serveur a l'original.
            return null;
        }
    }

    private async Task KeepAsync(string accountId, string folder, MessageContent content)
    {
        using var buffer = new MemoryStream();
        await content.WriteMessageAsync(buffer).ConfigureAwait(false);
        cache!.SaveContent(accountId, folder, content.Uid, buffer.ToArray());

        // Son texte devient cherchable (sur cet ordinateur seulement).
        cache.IndexBody(accountId, folder, content.Uid, $"{content.From} {content.To} {content.Cc}\n{Compose.ReplyBuilder.PlainText(content)}");
    }
}
