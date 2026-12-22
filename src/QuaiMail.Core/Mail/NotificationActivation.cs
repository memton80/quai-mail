using System.Globalization;
using QuaiMail.Core.Agent;

namespace QuaiMail.Core.Mail;

/// <summary>Ce que l'utilisateur a choisi sur une notification.</summary>
public enum NotificationAction
{
    /// <summary>Clic sur la notification : ouvrir le mail (ou la boîte de réception s'il y en a plusieurs).</summary>
    Open,

    /// <summary>« Répondre » : le mail et une réponse prête à écrire (jamais envoyée sans le bouton Envoyer).</summary>
    Reply,

    /// <summary>« Marquer comme lu ».</summary>
    MarkRead,
}

/// <summary>
/// Clic sur une notification de nouveaux mails : compte (identifiant interne), mails concernés de sa boîte de réception, et
/// action. Rendu par Windows sous forme de texte : tout est vérifié à la lecture.
/// </summary>
public sealed record NotificationActivation(string AccountId, IReadOnlyList<uint> Uids, NotificationAction Action = NotificationAction.Open)
{
    private const string AccountKey = "account";
    private const string UidsKey = "uids";
    private const string ActionKey = "action";
    private const int MaxUids = 50;

    /// <summary>Mail à ouvrir : seulement si la notification n'en annonce qu'un.</summary>
    public uint? Uid => Uids.Count == 1 ? Uids[0] : null;

    /// <summary>Paramètres à attacher à la notification, ou à l'un de ses boutons.</summary>
    public IReadOnlyDictionary<string, string> ToArguments() => new Dictionary<string, string>
    {
        [AccountKey] = AccountId,
        [UidsKey] = string.Join(',', Uids.Take(MaxUids).Select(u => u.ToString(CultureInfo.InvariantCulture))),
        [ActionKey] = Action.ToString(),
    };

    /// <returns><c>null</c> si ce ne sont pas les paramètres d'une notification de Quai Mail.</returns>
    public static NotificationActivation? From(IEnumerable<KeyValuePair<string, string>>? arguments)
    {
        var values = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var (key, value) in arguments ?? [])
        {
            values[key] = value;
        }

        if (!AgentLaunch.IsAccountId(values.GetValueOrDefault(AccountKey)))
        {
            return null;
        }

        var uids = (values.GetValueOrDefault(UidsKey) ?? string.Empty)
            .Split(',', StringSplitOptions.RemoveEmptyEntries)
            .Select(u => uint.TryParse(u, NumberStyles.None, CultureInfo.InvariantCulture, out var uid) ? uid : 0)
            .Where(u => u > 0)
            .Take(MaxUids)
            .ToList();
        var action = Enum.TryParse<NotificationAction>(values.GetValueOrDefault(ActionKey), out var parsed) && Enum.IsDefined(parsed) ? parsed : NotificationAction.Open;
        return new NotificationActivation(values[AccountKey], uids, action);
    }
}
