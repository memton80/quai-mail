using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using QuaiMail.Core.Backup;
using QuaiMail.Core.Localization;
using QuaiMail.Core.Services;
using QuaiMail.Core.Storage;

namespace QuaiMail.Core.ViewModels;

/// <summary>Réglages : « Sauvegarder les réglages… » et « Restaurer… ». Le résultat s'affiche sous les boutons.</summary>
public sealed partial class BackupViewModel : ObservableObject
{
    private readonly SettingsBackup _backup;
    private readonly IFileDialogs _files;
    private readonly IStrings _strings;
    private readonly TimeProvider _time;
    private readonly ILogger _logger;

    public BackupViewModel(SettingsBackup backup, IFileDialogs files, IStrings strings, TimeProvider? time = null, ILogger<BackupViewModel>? logger = null)
    {
        _backup = backup;
        _files = files;
        _strings = strings;
        _time = time ?? TimeProvider.System;
        _logger = logger ?? (ILogger)NullLogger.Instance;
    }

    /// <summary>Réglages restaurés : la fenêtre montre les comptes ajoutés.</summary>
    public event EventHandler? Restored;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasStatus))]
    public partial string? Status { get; set; }

    [ObservableProperty]
    public partial bool HasFailed { get; set; }

    public bool HasStatus => Status is not null;

    [RelayCommand]
    public async Task SaveAsync()
    {
        try
        {
            if (await _files.PickSaveLocationAsync($"Quai Mail {_time.GetLocalNow():yyyy-MM-dd}.json") is { } path)
            {
                await AtomicFile.WriteAsync(path, _backup.WriteAsync);
                Show("Backup_Saved", failed: false, path);
            }
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            _logger.LogWarning("Réglages non sauvegardés ({Error})", ex.GetType().Name);
            Show("Backup_SaveFailed", failed: true);
        }
    }

    [RelayCommand]
    public async Task RestoreAsync()
    {
        try
        {
            if (await _files.PickBackupFileAsync() is not { } path)
            {
                return;
            }

            await using var file = File.OpenRead(path);
            var result = await _backup.RestoreAsync(file);
            _logger.LogInformation("Réglages restaurés ({Count} compte(s) ajouté(s))", result.Accounts);
            Show(result.Accounts > 0 ? "Backup_RestoredAccounts" : "Backup_Restored", failed: false, result.Accounts);
            Restored?.Invoke(this, EventArgs.Empty);
        }
        catch (InvalidDataException)
        {
            Show("Backup_NotABackup", failed: true);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            _logger.LogWarning("Réglages non restaurés ({Error})", ex.GetType().Name);
            Show("Backup_RestoreFailed", failed: true);
        }
    }

    private void Show(string key, bool failed, object? detail = null)
    {
        HasFailed = failed;
        Status = detail is null ? _strings.Get(key) : _strings.Format(key, detail);
    }
}
