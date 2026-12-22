namespace QuaiMail.Core.Agent;

/// <summary>
/// Clic sur une notification de l'agent : <c>QuaiMail.exe --inbox &lt;compte&gt;</c> ouvre Quai Mail sur la boîte de
/// réception de ce compte, et <c>--message &lt;uid&gt;</c> le mail annoncé. Seuls un identifiant interne de compte
/// (32 chiffres hexadécimaux, jamais une adresse) et un nombre sont acceptés.
/// </summary>
public static class AgentLaunch
{
    public const string InboxSwitch = "--inbox";

    public const string MessageSwitch = "--message";

    /// <summary>Arguments à passer à Quai Mail pour ouvrir la boîte de réception de ce compte.</summary>
    public static string InboxArguments(string accountId) =>
        IsAccountId(accountId) ? $"{InboxSwitch} {accountId}" : throw new ArgumentException("Identifiant de compte invalide.", nameof(accountId));

    /// <summary>
    /// Cherche <c>--inbox &lt;id&gt;</c> dans des arguments, découpés (ligne de commande) ou non (lancement redirigé vers
    /// la fenêtre déjà ouverte, qui reçoit une seule chaîne).
    /// </summary>
    public static bool TryGetInbox(IEnumerable<string?> arguments, out string accountId)
    {
        accountId = ValuesOf(arguments, InboxSwitch).FirstOrDefault(IsAccountId) ?? string.Empty;
        return accountId.Length > 0;
    }

    /// <summary>Mail annoncé par la notification (<c>--message &lt;uid&gt;</c>), 0 s'il n'y en a pas (plusieurs nouveaux mails).</summary>
    public static bool TryGetMessage(IEnumerable<string?> arguments, out uint uid)
    {
        uid = ValuesOf(arguments, MessageSwitch)
            .Select(v => uint.TryParse(v, System.Globalization.NumberStyles.None, System.Globalization.CultureInfo.InvariantCulture, out var parsed) ? parsed : 0)
            .FirstOrDefault(v => v > 0);
        return uid > 0;
    }

    private static IEnumerable<string> ValuesOf(IEnumerable<string?> arguments, string name)
    {
        ArgumentNullException.ThrowIfNull(arguments);
        var words = arguments
            .SelectMany(a => (a ?? string.Empty).Split([' ', '\t', '"'], StringSplitOptions.RemoveEmptyEntries))
            .ToList();
        return Enumerable.Range(0, Math.Max(0, words.Count - 1))
            .Where(i => string.Equals(words[i], name, StringComparison.OrdinalIgnoreCase))
            .Select(i => words[i + 1]);
    }

    /// <summary>Format des identifiants de <see cref="Accounts.Account.Id"/> (<c>Guid.ToString("N")</c>).</summary>
    public static bool IsAccountId(string? value) =>
        value is { Length: 32 } && value.All(c => c is (>= '0' and <= '9') or (>= 'a' and <= 'f'));
}
