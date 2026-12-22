using System.Text.Json;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using QuaiMail.Core.Models;

namespace QuaiMail.Core.Storage;

/// <summary>Réglages de l'application, lus une fois puis enregistrés à chaque modification.</summary>
public interface ISettingsService
{
    /// <summary>Déclenché après chaque modification enregistrée.</summary>
    event EventHandler? Changed;

    /// <summary>Copie des réglages en vigueur.</summary>
    AppSettings Current { get; }

    /// <summary>Applique une modification, l'enregistre et notifie si quelque chose a changé.</summary>
    void Update(Action<AppSettings> change);
}

public sealed class JsonSettingsService : ISettingsService
{
    private readonly string _path;
    private readonly ILogger _logger;
    private readonly Lock _gate = new();
    private AppSettings? _settings;

    public JsonSettingsService(AppPaths paths, ILogger<JsonSettingsService>? logger = null)
        : this(paths.SettingsFile, logger)
    {
    }

    public JsonSettingsService(string path, ILogger<JsonSettingsService>? logger = null)
    {
        _path = path;
        _logger = logger ?? NullLogger<JsonSettingsService>.Instance;
    }

    public event EventHandler? Changed;

    public AppSettings Current
    {
        get
        {
            lock (_gate)
            {
                return Load().Clone();
            }
        }
    }

    public void Update(Action<AppSettings> change)
    {
        ArgumentNullException.ThrowIfNull(change);

        lock (_gate)
        {
            var current = Load();
            var updated = current.Clone();
            change(updated);
            updated.Normalize();
            if (Same(current, updated))
            {
                return;
            }

            _settings = updated;
            try
            {
                JsonFile.Write(_path, updated, QuaiMailJsonContext.Default.AppSettings);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                // Le réglage reste appliqué pour cette session même s'il n'a pas pu être enregistré.
                _logger.LogWarning(ex, "Enregistrement des réglages impossible");
            }
        }

        Changed?.Invoke(this, EventArgs.Empty);
    }

    private static bool Same(AppSettings a, AppSettings b) =>
        a.Theme == b.Theme
        && a.BlockRemoteImages == b.BlockRemoteImages
        && a.ShowNotifications == b.ShowNotifications
        && a.ShowUnreadBadge == b.ShowUnreadBadge
        && a.CheckForUpdates == b.CheckForUpdates
        && a.LookUpPgpKeys == b.LookUpPgpKeys
        && a.NavPaneCompact == b.NavPaneCompact
        && a.BackgroundAgent == b.BackgroundAgent
        && a.Window == b.Window
        && a.UndoSendSeconds == b.UndoSendSeconds
        && a.ShowPreviews == b.ShowPreviews
        && a.RememberRecipients == b.RememberRecipients
        && a.MessageSort == b.MessageSort
        && a.GroupConversations == b.GroupConversations
        && a.ReaderTextSize == b.ReaderTextSize
        && a.NavPaneWidth == b.NavPaneWidth
        && a.ListPaneWidth == b.ListPaneWidth
        && a.CollapsedAccounts.SequenceEqual(b.CollapsedAccounts, StringComparer.Ordinal);

    private AppSettings Load()
    {
        if (_settings is not null)
        {
            return _settings;
        }

        try
        {
            _settings = JsonFile.Read(_path, QuaiMailJsonContext.Default.AppSettings) ?? new AppSettings();
        }
        catch (Exception ex) when (ex is JsonException or NotSupportedException or IOException or UnauthorizedAccessException)
        {
            _logger.LogWarning(ex, "Réglages illisibles, retour aux valeurs par défaut");
            try
            {
                JsonFile.Quarantine(_path);
            }
            catch (Exception quarantine) when (quarantine is IOException or UnauthorizedAccessException)
            {
                // Le fichier illisible reste en place ; il sera remplacé au prochain enregistrement.
            }

            _settings = new AppSettings();
        }

        _settings.Normalize();
        return _settings;
    }
}
