namespace QuaiMail.Core.Mail;

/// <summary>Rôle particulier d'un dossier (annoncé par le serveur, extension SPECIAL-USE, ou boîte de réception).</summary>
public enum FolderRole
{
    None,
    Inbox,
    Drafts,
    Sent,
    Archive,
    Junk,
    Trash,
}

/// <summary>Un dossier IMAP.</summary>
/// <param name="FullName">Chemin complet côté serveur (« INBOX », « Archives/2026 ») : identifiant du dossier.</param>
/// <param name="Name">Nom affiché (dernier élément du chemin).</param>
/// <param name="Depth">Niveau dans l'arborescence (0 = racine).</param>
/// <param name="CanSelect">Faux pour un simple conteneur (\Noselect) : pas de mails dedans.</param>
public sealed record MailFolderInfo(string FullName, string Name, int Depth, FolderRole Role, bool CanSelect, int Unread, int Total);

/// <summary>Filtre de la liste des mails : tous, seulement les non lus, les lus, ou ceux qui ont une étoile.</summary>
public enum ReadFilter
{
    All,
    Unread,
    Read,
    Flagged,
}

/// <summary>En-tête d'un mail dans une liste (rien du corps).</summary>
public sealed record MessageHeader(
    uint Uid,
    string Subject,
    string FromName,
    string FromAddress,
    DateTimeOffset Date,
    bool IsRead,
    bool IsFlagged,
    long Size)
{
    /// <summary>Au moins une pièce jointe (d'après la structure du mail, sans le télécharger).</summary>
    public bool HasAttachments { get; init; }

    /// <summary>Déjà répondu, depuis Quai Mail ou ailleurs (drapeau <c>\Answered</c>).</summary>
    public bool IsAnswered { get; init; }

    /// <summary>Déjà transféré (mot-clé <c>$Forwarded</c>).</summary>
    public bool IsForwarded { get; init; }

    /// <summary>Début du texte (vide : inconnu).</summary>
    public string Preview { get; init; } = string.Empty;

    /// <summary>Identifiant du mail (Message-Id, sans chevrons) : le même dans tous les dossiers où il est rangé.</summary>
    public string MessageId { get; init; } = string.Empty;

    /// <summary>Mails précédents de la conversation (Message-Id séparés par des espaces, du plus ancien au plus récent).</summary>
    public string Thread { get; init; } = string.Empty;

    /// <summary>Expéditeur tel qu'affiché : son nom, sinon son adresse.</summary>
    public string Sender => string.IsNullOrWhiteSpace(FromName) ? FromAddress : FromName;

    /// <summary>Le mail passe le filtre (lu / non lu, étoile).</summary>
    public bool Matches(ReadFilter filter) => filter switch
    {
        ReadFilter.Unread => !IsRead,
        ReadFilter.Read => IsRead,
        ReadFilter.Flagged => IsFlagged,
        _ => true,
    };
}

/// <summary>Une page d'en-têtes, du plus récent au plus ancien.</summary>
/// <param name="UidValidity">Valeur UIDVALIDITY du dossier : si elle change, les identifiants en cache ne valent plus rien.</param>
/// <param name="Total">Nombre total de mails dans le dossier (qui passent le filtre demandé).</param>
public sealed record MessagePage(uint UidValidity, int Total, IReadOnlyList<MessageHeader> Messages)
{
    public static MessagePage Empty { get; } = new(0, 0, []);

    /// <summary>Prochain UID du dossier au moment de la lecture (0 : inconnu) : un UID plus grand est arrivé depuis.</summary>
    public uint UidNext { get; init; }
}

/// <summary>Complément d'une ligne de la liste, lu après elle : début du texte et pièces jointes.</summary>
public sealed record MessageDetails(uint Uid, string Preview, bool HasAttachments);

/// <summary>État d'un mail sur le serveur.</summary>
public sealed record MessageState(uint Uid, bool IsRead, bool IsFlagged)
{
    public bool IsAnswered { get; init; }

    public bool IsForwarded { get; init; }
}

/// <summary>Un mail auquel l'utilisateur vient de répondre, ou qu'il vient de transférer.</summary>
public sealed record AnsweredMail(string AccountId, string Folder, uint Uid, bool Forwarded);

/// <summary>État de plusieurs mails d'un dossier ; ceux que le serveur n'a plus n'y sont pas.</summary>
public sealed record FolderStates(uint UidValidity, IReadOnlyList<MessageState> States)
{
    /// <summary>Nombre de mails non lus du dossier entier (<c>null</c> : inconnu).</summary>
    public int? Unread { get; init; }
}
