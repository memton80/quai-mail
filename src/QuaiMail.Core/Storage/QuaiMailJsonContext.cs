using System.Text.Json;
using System.Text.Json.Serialization;
using QuaiMail.Core.Accounts;
using QuaiMail.Core.Drafts;
using QuaiMail.Core.Mail;
using QuaiMail.Core.Models;
using QuaiMail.Core.Outbox;

namespace QuaiMail.Core.Storage;

/// <summary>
/// Sérialisation des fichiers JSON de Quai Mail, générée à la compilation : aucune réflexion, ce qui permet de réduire
/// l'application à la publication (trimming). Propriétés et énumérations en camelCase, indentation, commentaires et
/// virgules finales tolérés.
/// </summary>
[JsonSourceGenerationOptions(
    WriteIndented = true,
    PropertyNamingPolicy = JsonKnownNamingPolicy.CamelCase,
    ReadCommentHandling = JsonCommentHandling.Skip,
    AllowTrailingCommas = true,
    Converters = [typeof(CamelCaseEnumConverter<AppTheme>), typeof(CamelCaseEnumConverter<MailSecurity>), typeof(CamelCaseEnumConverter<DraftKind>), typeof(CamelCaseEnumConverter<AccountAuth>),
        typeof(CamelCaseEnumConverter<OutboxReason>), typeof(CamelCaseEnumConverter<OutboxState>), typeof(CamelCaseEnumConverter<MailError>),
        typeof(CamelCaseEnumConverter<MessageSort>)])]
[JsonSerializable(typeof(AppSettings))]
[JsonSerializable(typeof(WindowState))]
[JsonSerializable(typeof(Draft))]
[JsonSerializable(typeof(AccountList))]
[JsonSerializable(typeof(OutboxMessage))]
[JsonSerializable(typeof(Safety.TrustedSenderList))]
[JsonSerializable(typeof(Contacts.ContactList))]
[JsonSerializable(typeof(Rules.MailRuleList))]
[JsonSerializable(typeof(Backup.BackupFile))]
internal sealed partial class QuaiMailJsonContext : JsonSerializerContext;

/// <summary>Énumération écrite en texte camelCase (<c>"dark"</c>) ; les nombres restent acceptés en lecture.</summary>
internal sealed class CamelCaseEnumConverter<TEnum>() : JsonStringEnumConverter<TEnum>(JsonNamingPolicy.CamelCase)
    where TEnum : struct, Enum;
