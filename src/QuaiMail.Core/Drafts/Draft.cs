using System.Text.Json.Serialization;

namespace QuaiMail.Core.Drafts;

/// <summary>Nouveau message, réponse, réponse à tous ou transfert.</summary>
public enum DraftKind
{
    New,
    Reply,
    ReplyAll,
    Forward,
}

/// <summary>Pièce jointe d'un brouillon : copiée dans le dossier du brouillon (rien ne dépend du fichier d'origine).</summary>
/// <param name="StoredName">Nom du fichier dans <c>drafts/&lt;id&gt;.files</c> (fabriqué par Quai Mail).</param>
public sealed record DraftAttachment(string FileName, string StoredName, long Size)
{
    /// <summary>Image montrée dans le texte (<c>cid:</c>), et non pièce jointe : son identifiant, sans chevrons.</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? ContentId { get; init; }
}

/// <summary>Mail auquel le brouillon répond, ou qu'il transfère : marqué comme tel quand le message part.</summary>
public sealed record DraftOrigin(string AccountId, string Folder, uint Uid);

/// <summary>Mail transféré avec sa mise en forme, ajouté sous le texte écrit par l'utilisateur.</summary>
/// <param name="Header">« De : …, Date : … » (une information par ligne).</param>
/// <param name="Html">Corps HTML nettoyé ; ses images jointes sont dans les pièces du brouillon.</param>
/// <param name="Text">Le même corps en texte brut.</param>
public sealed record QuotedMail(string Header, string Html, string Text);

/// <summary>
/// Message en cours d'écriture, enregistré en local (<c>drafts/&lt;id&gt;.json</c>, pièces jointes dans
/// <c>drafts/&lt;id&gt;.files</c>) : une mise à jour ou un plantage ne le perd jamais. Copié aussi dans le dossier
/// Brouillons du serveur. Il n'est envoyé que sur geste explicite (bouton Envoyer).
/// </summary>
public sealed class Draft
{
    public string Id { get; set; } = NewId();

    /// <summary>Compte d'envoi (identifiant interne).</summary>
    public string? AccountId { get; set; }

    /// <summary>Alias d'envoi (<c>null</c> : l'adresse du compte).</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? From { get; set; }

    public DraftKind Kind { get; set; } = DraftKind.New;

    public string To { get; set; } = string.Empty;

    public string Cc { get; set; } = string.Empty;

    public string Bcc { get; set; } = string.Empty;

    public string Subject { get; set; } = string.Empty;

    public string Body { get; set; } = string.Empty;

    /// <summary>Le même texte avec sa mise en forme (fragment HTML, voir <c>RichText</c>) ; <c>null</c> : texte brut.</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? BodyHtml { get; set; }

    /// <summary>Réponse à une invitation (iCalendar), jointe au message pour l'agenda de l'organisateur.</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? Calendar { get; set; }

    /// <summary>En réponse à ce mail (Message-Id, sans chevrons).</summary>
    public string? InReplyTo { get; set; }

    /// <summary>Fil de discussion (Message-Id des mails précédents).</summary>
    public List<string> References { get; set; } = [];

    /// <summary>Mail d'origine d'une réponse ou d'un transfert (<c>null</c> : aucun, ou inconnu).</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public DraftOrigin? Origin { get; set; }

    public List<DraftAttachment> Attachments { get; set; } = [];

    /// <summary>Mail transféré avec sa mise en forme (<c>null</c> : aucun, ou repris en texte dans le corps).</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public QuotedMail? Quoted { get; set; }

    /// <summary>Signature de texte placée dans le corps (celle du compte d'envoi), pour la remplacer s'il change.</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? Signature { get; set; }

    /// <summary>Signer avec OpenPGP à l'envoi ; <c>null</c> = selon qu'une clé existe pour l'adresse d'envoi.</summary>
    public bool? Sign { get; set; }

    /// <summary>Copie dans le dossier Brouillons du serveur (UID), à remplacer à chaque synchronisation.</summary>
    public uint? ServerUid { get; set; }

    /// <summary>Dossier Brouillons où se trouve <see cref="ServerUid"/>.</summary>
    public string? ServerFolder { get; set; }

    /// <summary>
    /// Dans la boîte d'envoi (l'utilisateur a cliqué sur Envoyer) : ni proposé parmi les brouillons, ni rouvert au démarrage.
    /// </summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
    public bool IsQueued { get; set; }

    /// <summary>Dernier enregistrement local.</summary>
    public DateTimeOffset UpdatedAt { get; set; }

    /// <summary>Rien n'a été écrit (à part la signature du compte) ni joint : il n'y a rien à garder.</summary>
    [JsonIgnore]
    public bool IsEmpty =>
        string.IsNullOrWhiteSpace(To)
        && string.IsNullOrWhiteSpace(Cc)
        && string.IsNullOrWhiteSpace(Bcc)
        && string.IsNullOrWhiteSpace(Subject)
        && Compose.SignatureBlock.IsBlank(Body, Signature)
        && Quoted is null
        && Attachments.Count == 0;

    public static string NewId() => Guid.NewGuid().ToString("N");

    /// <summary>Identifiant fabriqué par <see cref="NewId"/> (32 chiffres hexadécimaux) : sert de nom de fichier.</summary>
    public static bool IsValidId(string? id)
    {
        if (id is not { Length: 32 })
        {
            return false;
        }

        foreach (var c in id)
        {
            if (!char.IsAsciiHexDigitLower(c) && !char.IsAsciiDigit(c))
            {
                return false;
            }
        }

        return true;
    }
}
