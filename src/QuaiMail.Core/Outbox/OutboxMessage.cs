using QuaiMail.Core.Mail;

namespace QuaiMail.Core.Outbox;

/// <summary>Pourquoi un message attend dans la boîte d'envoi.</summary>
public enum OutboxReason
{
    /// <summary>Serveur injoignable au moment du clic sur Envoyer : il part dès que la connexion revient.</summary>
    Offline,

    /// <summary>Quelques secondes pour changer d'avis (« Annuler ») : il part ensuite tout seul.</summary>
    Undo,

    /// <summary>« Envoyer plus tard » : il part au moment choisi, ou à la prochaine ouverture de Quai Mail.</summary>
    Scheduled,
}

/// <summary>Où en est un message de la boîte d'envoi.</summary>
public enum OutboxState
{
    /// <summary>Il partira à partir de <see cref="OutboxMessage.SendAt"/>.</summary>
    Waiting,

    /// <summary>Remise au serveur en cours (noté avant de commencer : une coupure de courant ne fait pas partir deux fois).</summary>
    Sending,

    /// <summary>Refusé, ou peut-être déjà parti : plus aucun essai sans l'utilisateur.</summary>
    Failed,
}

/// <summary>
/// Message pour lequel l'utilisateur a cliqué sur Envoyer, et qui n'est pas encore parti. Son brouillon (même
/// identifiant) reste sur cet ordinateur, marqué <see cref="Drafts.Draft.IsQueued"/> : on peut toujours le reprendre.
/// </summary>
public sealed class OutboxMessage
{
    /// <summary>Identifiant du brouillon.</summary>
    public string Id { get; set; } = string.Empty;

    public string? AccountId { get; set; }

    public string Subject { get; set; } = string.Empty;

    /// <summary>Destinataires, tels qu'affichés dans la liste.</summary>
    public string To { get; set; } = string.Empty;

    public OutboxReason Reason { get; set; }

    public OutboxState State { get; set; }

    /// <summary>Clic sur Envoyer.</summary>
    public DateTimeOffset QueuedAt { get; set; }

    /// <summary>Pas avant ce moment (prochain essai).</summary>
    public DateTimeOffset SendAt { get; set; }

    public int Attempts { get; set; }

    /// <summary>Dernière erreur du serveur d'envoi.</summary>
    public MailError? Error { get; set; }

    /// <summary>Connexion coupée pendant la remise : il est peut-être parti, à vérifier avant de le renvoyer.</summary>
    public bool MayHaveBeenSent { get; set; }
}
