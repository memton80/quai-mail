using MimeKit;
using MimeKit.Cryptography;
using MimeKit.Text;

namespace QuaiMail.Core.Reading;

/// <summary>Une pièce jointe du mail ouvert.</summary>
/// <param name="IsExecutable">Type qui exécute du code à l'ouverture : avertissement avant de l'enregistrer.</param>
public sealed record AttachmentInfo(int Index, string FileName, string ContentType, long Size, bool IsExecutable);

/// <summary>Protection qui empêche Quai Mail de montrer le contenu d'un mail.</summary>
public enum MailEncryption
{
    None,

    /// <summary>Chiffré en OpenPGP (PGP/MIME, ou bloc « BEGIN PGP MESSAGE » dans le texte).</summary>
    OpenPgp,

    /// <summary>Chiffré en S/MIME (certificat).</summary>
    Smime,

    /// <summary>Signé en S/MIME « opaque » : le contenu est enfermé dans la signature.</summary>
    SmimeSigned,
}

/// <summary>
/// Un mail ouvert : en-têtes à afficher, corps (HTML et / ou texte), pièces jointes et images jointes. Lu par MimeKit ;
/// le HTML n'est jamais affiché tel quel (voir <see cref="BodyHtml"/>).
/// </summary>
public sealed class MessageContent
{
    private static readonly FormatOptions AsReceived = CreateAsReceived();

    private readonly MimeMessage _message;
    private readonly IReadOnlyList<MimeEntity> _attachments;
    private readonly Dictionary<string, MimePart> _images;

    private MessageContent(uint uid, MimeMessage message)
    {
        _message = message;
        Uid = uid;
        Subject = message.Subject ?? string.Empty;
        var from = message.From.Mailboxes.FirstOrDefault();
        FromName = from?.Name ?? string.Empty;
        FromAddress = from?.Address ?? string.Empty;
        To = Describe(message.To);
        Cc = Describe(message.Cc);
        InReplyTo = string.IsNullOrEmpty(message.InReplyTo) ? null : message.InReplyTo;
        BccAddresses = [.. message.Bcc.Mailboxes.Select(m => new MailboxAddress(m.Name, m.Address))];
        ReplyTo = Describe(message.ReplyTo);
        MessageId = message.MessageId;
        References = [.. message.References];
        ToAddresses = [.. message.To.Mailboxes.Select(m => new MailboxAddress(m.Name, m.Address))];
        CcAddresses = [.. message.Cc.Mailboxes.Select(m => new MailboxAddress(m.Name, m.Address))];
        ReplyToAddresses = [.. message.ReplyTo.Mailboxes.Select(m => new MailboxAddress(m.Name, m.Address))];
        Date = message.Date;
        var html = MessageParts.Body(message, TextFormat.Html);
        var text = MessageParts.Body(message, TextFormat.Plain);
        Html = MessageParts.JoinHtml(html);
        Text = MessageParts.JoinText(text);
        Encryption = MessageParts.DetectEncryption(message, Text);
        Authentication = Safety.MessageSafety.Authentication(message);
        AuthenticationOnTop = Safety.MessageSafety.ResultsAreOnTop(message);
        Links = Safety.MessageSafety.Links(Html);
        Unsubscribe = UnsubscribeInfo.From(message);
        Invitation = Invitations.Invitation.From(message);

        _images = message.BodyParts
            .OfType<MimePart>()
            .Where(p => !string.IsNullOrEmpty(p.ContentId) && p.ContentType.MediaType.Equals("image", StringComparison.OrdinalIgnoreCase))
            .GroupBy(p => p.ContentId!.Trim('<', '>', ' '), StringComparer.OrdinalIgnoreCase)
            .ToDictionary(g => g.Key, g => g.First(), StringComparer.OrdinalIgnoreCase);

        // Signature OpenPGP (PGP/MIME) : vérifiée et montrée dans un bandeau, jamais proposée comme pièce jointe.
        PgpSigned = message.Body is MultipartSigned { Count: 2 } signed
            && signed[1] is MimePart signature && signature.ContentType.IsMimeType("application", "pgp-signature")
            ? signed
            : null;

        // Tout ce qui n'est ni le texte montré, ni une image montrée dans le corps : y compris les PDF et photos envoyés
        // « dans le corps » (Content-Disposition: inline, fréquent avec Apple Mail).
        _attachments = [.. MessageParts.Attachments(message, html.Concat(text).ToHashSet(), Html)
            .Where(a => PgpSigned is null || !ReferenceEquals(a, PgpSigned[1]))];
        Attachments = [.. _attachments.Select((entity, index) =>
        {
            var name = AttachmentRules.AttachmentFileName(
                entity switch
                {
                    MimePart part => part.FileName,
                    MessagePart => (entity.ContentType.Name ?? "message") + ".eml",
                    _ => entity.ContentType.Name,
                },
                entity.ContentType.MimeType);
            return new AttachmentInfo(index, name, entity.ContentType.MimeType, MeasureAsync(entity).GetAwaiter().GetResult(), AttachmentRules.IsExecutable(name));
        })];
    }

    public uint Uid { get; }

    public string Subject { get; }

    public string FromName { get; }

    public string FromAddress { get; }

    /// <summary>Expéditeur affiché : « Nom &lt;adresse&gt; », ou l'adresse seule.</summary>
    public string From => string.IsNullOrWhiteSpace(FromName) ? FromAddress : $"{FromName} <{FromAddress}>";

    public string To { get; }

    public string Cc { get; }

    /// <summary>Adresse de réponse demandée par l'expéditeur (vide si aucune).</summary>
    public string ReplyTo { get; }

    /// <summary>Identifiant du mail (Message-Id, sans chevrons), pour le fil des réponses.</summary>
    public string? MessageId { get; }

    public IReadOnlyList<string> References { get; }

    public IReadOnlyList<MailboxAddress> ToAddresses { get; }

    public IReadOnlyList<MailboxAddress> CcAddresses { get; }

    public IReadOnlyList<MailboxAddress> ReplyToAddresses { get; }

    /// <summary>Copie cachée : seulement dans un brouillon ou un mail que l'on a envoyé.</summary>
    public IReadOnlyList<MailboxAddress> BccAddresses { get; }

    /// <summary>Mail auquel celui-ci répond (Message-Id, sans chevrons).</summary>
    public string? InReplyTo { get; }

    public DateTimeOffset Date { get; }

    /// <summary>Corps HTML tel que reçu (jamais affiché sans nettoyage).</summary>
    public string? Html { get; }

    public string? Text { get; }

    public IReadOnlyList<AttachmentInfo> Attachments { get; }

    /// <summary>Tout le mail est signé en OpenPGP (PGP/MIME) : sa signature est vérifiée (voir <c>SignatureChecker</c>).</summary>
    public bool IsPgpSigned => PgpSigned is not null;

    /// <summary>Le corps signé et sa signature, tels que reçus (ils ne doivent pas être modifiés avant la vérification).</summary>
    internal MultipartSigned? PgpSigned { get; }

    /// <summary>Contenu que Quai Mail ne sait pas ouvrir (chiffré, ou signé S/MIME « opaque ») : à expliquer, pas à montrer vide.</summary>
    public MailEncryption Encryption { get; }

    /// <summary>Verdict du serveur de réception sur l'expéditeur (voir <see cref="Safety.MessageSafety"/>).</summary>
    public Safety.AuthenticationVerdict Authentication { get; }

    /// <summary>Ce verdict n'a pas pu être écrit par l'expéditeur : seul compte alors une réussite.</summary>
    public bool AuthenticationOnTop { get; }

    /// <summary>Le serveur de réception n'a pas pu confirmer l'expéditeur.</summary>
    public bool AuthenticationFailed => Authentication == Safety.AuthenticationVerdict.Failed;

    /// <summary>Invitation d'agenda (<c>null</c> : aucune).</summary>
    public Invitations.Invitation? Invitation { get; }

    /// <summary>Façons de se désabonner de la liste d'où vient ce mail (<c>null</c> : ce n'est pas une liste, ou elle ne le dit pas).</summary>
    public UnsubscribeInfo? Unsubscribe { get; }

    /// <summary>Liens http et https du corps HTML, avec leur texte visible.</summary>
    public IReadOnlyList<Safety.MailLink> Links { get; }

    /// <summary>Identifiants des images jointes (référencées en <c>cid:</c> dans le HTML).</summary>
    public IReadOnlyCollection<string> ContentIds => _images.Keys;

    public static MessageContent FromMime(uint uid, MimeMessage message)
    {
        ArgumentNullException.ThrowIfNull(message);
        return new MessageContent(uid, message);
    }

    /// <summary>
    /// Corps à afficher, nettoyé : le HTML s'il y en a un, sinon le texte (liens rendus cliquables), sinon rien.
    /// </summary>
    public CleanedHtml BodyHtml(bool allowRemoteImages)
    {
        if (!string.IsNullOrWhiteSpace(Html))
        {
            return HtmlCleaner.Clean(Html, allowRemoteImages, ContentIds);
        }

        if (string.IsNullOrEmpty(Text))
        {
            return new CleanedHtml(string.Empty, 0);
        }

        return HtmlCleaner.Clean(MessageParts.PlainToHtml(Text), allowRemoteImages, ContentIds);
    }

    /// <summary>Image jointe (<c>cid:</c>) décodée, pour l'hôte local de la page.</summary>
    public async Task<(string ContentType, byte[] Data)?> GetImageAsync(string contentId, CancellationToken cancellationToken = default)
    {
        if (!_images.TryGetValue(contentId, out var part) || part.Content is null)
        {
            return null;
        }

        using var buffer = new MemoryStream();
        await part.Content.DecodeToAsync(buffer, cancellationToken).ConfigureAwait(false);
        return (part.ContentType.MimeType, buffer.ToArray());
    }

    /// <summary>Le mail complet, tel que reçu (en-têtes, corps, pièces jointes, signature).</summary>
    public Task WriteMessageAsync(Stream destination, CancellationToken cancellationToken = default) =>
        _message.WriteToAsync(AsReceived, destination, cancellationToken);

    /// <summary>En-têtes complets, tels que reçus : serveurs traversés, contrôles d'authentification, logiciel d'envoi…</summary>
    public string RawHeaders()
    {
        using var buffer = new MemoryStream();
        _message.WriteTo(AsReceived, buffer, headersOnly: true);
        return System.Text.Encoding.UTF8.GetString(buffer.ToArray()).TrimEnd();
    }

    private static FormatOptions CreateAsReceived()
    {
        var options = FormatOptions.Default.Clone();
        options.NewLineFormat = NewLineFormat.Dos;
        return options;
    }

    /// <summary>Écrit le contenu décodé d'une pièce jointe (enregistrement : voir <c>AtomicFile</c>).</summary>
    public async Task WriteAttachmentAsync(int index, Stream destination, CancellationToken cancellationToken = default)
    {
        switch (_attachments[index])
        {
            case MimePart { Content: { } content }:
                await content.DecodeToAsync(destination, cancellationToken).ConfigureAwait(false);
                break;
            case MessagePart { Message: { } attached }:
                await attached.WriteToAsync(destination, cancellationToken).ConfigureAwait(false);
                break;
            default:
                throw new InvalidOperationException("Pièce jointe vide.");
        }
    }

    private static string Describe(InternetAddressList list) =>
        string.Join(", ", list.Mailboxes.Select(m => string.IsNullOrWhiteSpace(m.Name) ? m.Address : $"{m.Name} <{m.Address}>"));

    private static async Task<long> MeasureAsync(MimeEntity entity)
    {
        await using var counter = new CountingStream();
        switch (entity)
        {
            case MimePart { Content: { } content }:
                await content.DecodeToAsync(counter).ConfigureAwait(false);
                break;
            case MessagePart { Message: { } attached }:
                await attached.WriteToAsync(counter).ConfigureAwait(false);
                break;
        }

        return counter.Length;
    }

    /// <summary>Compte les octets écrits, sans les garder.</summary>
    private sealed class CountingStream : Stream
    {
        private long _length;

        public override bool CanRead => false;

        public override bool CanSeek => false;

        public override bool CanWrite => true;

        public override long Length => _length;

        public override long Position
        {
            get => _length;
            set => throw new NotSupportedException();
        }

        public override void Write(byte[] buffer, int offset, int count) => _length += count;

        public override void Write(ReadOnlySpan<byte> buffer) => _length += buffer.Length;

        public override ValueTask WriteAsync(ReadOnlyMemory<byte> buffer, CancellationToken cancellationToken = default)
        {
            _length += buffer.Length;
            return ValueTask.CompletedTask;
        }

        public override Task WriteAsync(byte[] buffer, int offset, int count, CancellationToken cancellationToken)
        {
            _length += count;
            return Task.CompletedTask;
        }

        public override void Flush()
        {
        }

        public override int Read(byte[] buffer, int offset, int count) => throw new NotSupportedException();

        public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();

        public override void SetLength(long value) => throw new NotSupportedException();
    }
}
