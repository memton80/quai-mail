using System.Text.Json.Serialization;

namespace QuaiMail.Core.Accounts;

/// <summary>Chiffrement de la connexion au serveur. Jamais de connexion en clair : il n'y a pas de valeur « aucun ».</summary>
public enum MailSecurity
{
    /// <summary>TLS dès la connexion (IMAP 993, SMTP 465).</summary>
    SslOnConnect,

    /// <summary>Connexion puis passage obligatoire en TLS (IMAP 143, SMTP 587) ; refusée si le serveur ne le propose pas.</summary>
    StartTls,
}

/// <summary>Façon de se connecter au compte.</summary>
public enum AccountAuth
{
    /// <summary>Identifiant et mot de passe (ou mot de passe d'application).</summary>
    Password,

    /// <summary>Connexion Google par le navigateur (OAuth2) : aucun mot de passe connu de Quai Mail.</summary>
    Google,

    /// <summary>Connexion Microsoft par le navigateur (OAuth2).</summary>
    Microsoft,
}

/// <summary>Un serveur (IMAP ou SMTP) : nom, port, chiffrement.</summary>
public sealed record MailServer
{
    public required string Host { get; init; }

    public required int Port { get; init; }

    public MailSecurity Security { get; init; } = MailSecurity.SslOnConnect;

    [JsonIgnore]
    public bool IsValid => MailAddressRules.IsValidHost(Host) && Port is > 0 and < 65536 && Enum.IsDefined(Security);
}

/// <summary>Autre adresse d'envoi d'un compte : mêmes serveurs, même identifiant (le fournisseur doit l'autoriser).</summary>
/// <param name="Name">Nom affiché aux destinataires (vide : celui du compte).</param>
public sealed record MailAlias(string Address, string Name);

/// <summary>
/// Un compte mail (fichier <c>accounts.json</c>). Aucun secret ici : le mot de passe est dans le coffre de Windows
/// (<see cref="ICredentialStore"/>), sous l'identifiant du compte.
/// </summary>
public sealed record Account
{
    public string Id { get; init; } = Guid.NewGuid().ToString("N");

    /// <summary>Adresse du compte (« alice@example.org »).</summary>
    public required string Address { get; init; }

    /// <summary>Nom affiché aux destinataires et dans la liste des comptes (l'adresse s'il est vide).</summary>
    public string DisplayName { get; init; } = string.Empty;

    /// <summary>Identifiant de connexion (souvent l'adresse elle-même).</summary>
    public required string UserName { get; init; }

    public required MailServer Imap { get; init; }

    public required MailServer Smtp { get; init; }

    /// <summary>
    /// Mot de passe, ou connexion par le navigateur (le coffre garde alors le jeton de renouvellement, jamais un mot de
    /// passe). Absent du fichier pour un compte à mot de passe (fichiers des versions précédentes inchangés).
    /// </summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
    public AccountAuth Auth { get; init; } = AccountAuth.Password;

    /// <summary>Signature de texte ajoutée aux messages écrits depuis ce compte (<c>null</c> : aucune).</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? Signature { get; init; }

    /// <summary>Autres adresses d'envoi (<c>null</c> : aucune).</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public IReadOnlyList<MailAlias>? Aliases { get; init; }

    /// <summary>
    /// Le compte tel qu'il écrit depuis cette adresse : même identifiant interne et mêmes serveurs, autre expéditeur. Une
    /// adresse qui n'est pas (ou plus) l'un de ses alias : le compte lui-même. Ne sert qu'à écrire, jamais à être enregistré.
    /// </summary>
    public Account WritingFrom(string? address) =>
        Aliases?.FirstOrDefault(a => string.Equals(a.Address, address, StringComparison.OrdinalIgnoreCase)) is { } alias
            ? this with { Address = alias.Address, DisplayName = string.IsNullOrWhiteSpace(alias.Name) ? DisplayName : alias.Name }
            : this;

    /// <summary>Expéditeurs possibles : le compte, puis ses alias.</summary>
    [JsonIgnore]
    public IReadOnlyList<Account> Senders => [this, .. (Aliases ?? []).Select(a => WritingFrom(a.Address))];

    /// <summary>L'adresse du compte, ou l'un de ses alias.</summary>
    public bool Owns(string? address) =>
        string.Equals(Address, address, StringComparison.OrdinalIgnoreCase) || (Aliases ?? []).Any(a => string.Equals(a.Address, address, StringComparison.OrdinalIgnoreCase));

    [JsonIgnore]
    public string Title => string.IsNullOrWhiteSpace(DisplayName) ? Address : DisplayName;
}
