using System.Text.Json;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using MimeKit;
using QuaiMail.Core.Drafts;
using QuaiMail.Core.Storage;

namespace QuaiMail.Core.Outbox;

/// <summary>
/// Boîte d'envoi sur cet ordinateur (<c>%LOCALAPPDATA%\QuaiMail\outbox</c>, à part du cache, qui peut être vidé) : pour
/// chaque message, son état (<c>&lt;id&gt;.json</c>) et le mail complet, déjà signé s'il devait l'être
/// (<c>&lt;id&gt;.eml</c>). Écritures d'un bloc ; les journaux ne contiennent que l'identifiant.
/// </summary>
public sealed class OutboxStore
{
    private readonly string _directory;
    private readonly ILogger _logger;

    public OutboxStore(AppPaths paths, ILogger<OutboxStore>? logger = null)
        : this(paths.OutboxDirectory, logger)
    {
    }

    public OutboxStore(string directory, ILogger<OutboxStore>? logger = null)
    {
        _directory = directory;
        _logger = logger ?? NullLogger<OutboxStore>.Instance;
    }

    /// <summary>Range un message prêt à partir : le mail d'abord, son état ensuite (sans lui, le mail n'existe pas).</summary>
    public async Task AddAsync(OutboxMessage item, MimeMessage message, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(item);
        ArgumentNullException.ThrowIfNull(message);
        Directory.CreateDirectory(_directory);
        await AtomicFile.WriteAsync(MailPath(item.Id), (stream, ct) => message.WriteToAsync(stream, ct), cancellationToken).ConfigureAwait(false);
        Save(item);
    }

    /// <summary>Note l'état d'un message (essai en cours, échec…).</summary>
    public void Save(OutboxMessage item)
    {
        ArgumentNullException.ThrowIfNull(item);
        AtomicFile.Write(StatePath(item.Id), JsonSerializer.SerializeToUtf8Bytes(item, QuaiMailJsonContext.Default.OutboxMessage));
    }

    public OutboxMessage? Load(string id)
    {
        if (!Draft.IsValidId(id) || !File.Exists(StatePath(id)))
        {
            return null;
        }

        try
        {
            var item = JsonSerializer.Deserialize(File.ReadAllBytes(StatePath(id)), QuaiMailJsonContext.Default.OutboxMessage);
            return item?.Id == id ? item : null;
        }
        catch (Exception ex) when (ex is JsonException or IOException or UnauthorizedAccessException or NotSupportedException)
        {
            _logger.LogWarning("Message {Id} de la boîte d'envoi illisible ({Error})", id, ex.GetType().Name);
            return null;
        }
    }

    /// <summary>Messages en attente, dans l'ordre des clics sur Envoyer.</summary>
    public IReadOnlyList<OutboxMessage> List() =>
        !Directory.Exists(_directory)
            ? []
            : [.. Directory.EnumerateFiles(_directory, "*.json")
                .Select(Path.GetFileNameWithoutExtension)
                .Select(id => Load(id!))
                .OfType<OutboxMessage>()
                .OrderBy(m => m.QueuedAt)];

    /// <summary>Le mail à remettre au serveur, <c>null</c> s'il est absent ou illisible.</summary>
    public MimeMessage? LoadMail(string id)
    {
        if (!Draft.IsValidId(id) || !File.Exists(MailPath(id)))
        {
            return null;
        }

        try
        {
            using var stream = File.OpenRead(MailPath(id));
            return MimeMessage.Load(stream);
        }
        catch (Exception ex) when (ex is FormatException or IOException or UnauthorizedAccessException)
        {
            _logger.LogWarning("Mail {Id} de la boîte d'envoi illisible ({Error})", id, ex.GetType().Name);
            return null;
        }
    }

    /// <summary>Parti, ou repris dans la rédaction : l'état d'abord, pour qu'il ne puisse plus partir.</summary>
    public void Remove(string id)
    {
        if (Draft.IsValidId(id))
        {
            File.Delete(StatePath(id));
            File.Delete(MailPath(id));
        }
    }

    private string StatePath(string id) => Path.Combine(_directory, id + ".json");

    private string MailPath(string id) => Path.Combine(_directory, id + ".eml");
}
