using System.Collections.ObjectModel;
using CommunityToolkit.Mvvm.ComponentModel;
using QuaiMail.Core.Accounts;
using QuaiMail.Core.Drafts;
using QuaiMail.Core.Localization;
using QuaiMail.Core.Mail;
using QuaiMail.Core.Services;

namespace QuaiMail.Core.ViewModels;

/// <summary>Une ligne de la liste des brouillons gardés sur cet ordinateur.</summary>
/// <param name="Details">Destinataires et date (« Léa · 10:42 »).</param>
/// <param name="DeleteName">Nom d'accessibilité du bouton « Supprimer ».</param>
public sealed record DraftItem(string Id, string Subject, string Details, string DeleteName);

/// <summary>
/// Brouillons gardés sur cet ordinateur (« Garder » en fermant un message, fermeture brutale, hors connexion), sauf celui
/// qui est ouvert : repris d'un clic, ou supprimés. Ceux du dossier Brouillons du serveur se reprennent depuis ce dossier.
/// </summary>
public sealed partial class DraftsViewModel : ObservableObject
{
    private readonly DraftStore _store;
    private readonly AccountStore _accounts;
    private readonly IMailService _mail;
    private readonly ShellViewModel _shell;
    private readonly ComposerViewModel _composer;
    private readonly IDialogService _dialogs;
    private readonly IStrings _strings;
    private readonly TimeProvider _time;

    public DraftsViewModel(DraftStore store, AccountStore accounts, IMailService mail, ShellViewModel shell, ComposerViewModel composer, IDialogService dialogs, IStrings strings, TimeProvider? time = null)
    {
        _store = store;
        _accounts = accounts;
        _mail = mail;
        _shell = shell;
        _composer = composer;
        _dialogs = dialogs;
        _strings = strings;
        _time = time ?? TimeProvider.System;
        Title = string.Empty;
        _composer.Closed += (_, _) => Refresh();
        _shell.PropertyChanged += (_, e) =>
        {
            if (e.PropertyName == nameof(ShellViewModel.CurrentDraft))
            {
                Refresh();
            }
        };
        Refresh();
    }

    public ObservableCollection<DraftItem> Items { get; } = [];

    [ObservableProperty]
    public partial bool HasDrafts { get; private set; }

    /// <summary>« Brouillons gardés (2) ».</summary>
    [ObservableProperty]
    public partial string Title { get; private set; }

    public void Refresh()
    {
        var now = _time.GetUtcNow();
        Items.Clear();
        foreach (var draft in _store.List().Where(d => d is { IsEmpty: false, IsQueued: false } && d.Id != _shell.CurrentDraft?.Id))
        {
            var subject = string.IsNullOrWhiteSpace(draft.Subject) ? _strings.Get("Draft_NoSubject") : draft.Subject.Trim();
            var to = string.IsNullOrWhiteSpace(draft.To) ? _strings.Get("Draft_NoRecipient") : draft.To.Trim();
            Items.Add(new DraftItem(draft.Id, subject, $"{to} · {MessageItemViewModel.ShortDate(draft.UpdatedAt, now)}", _strings.Format("Draft_DeleteName", subject)));
        }

        HasDrafts = Items.Count > 0;
        Title = _strings.Format("Draft_KeptTitle", Items.Count);
    }

    public Task<bool> ResumeAsync(DraftItem item) => _composer.ResumeAsync(item.Id);

    /// <summary>Supprime un brouillon gardé, après confirmation : ici, et sa copie dans Brouillons s'il en a une.</summary>
    public async Task<bool> DeleteAsync(DraftItem item)
    {
        ArgumentNullException.ThrowIfNull(item);
        if (_store.Load(item.Id) is not { } draft
            || !await _dialogs.ConfirmAsync(_strings.Get("Draft_DeleteTitle"), _strings.Format("Draft_DeleteMessage", item.Subject), _strings.Get("KeepDraft_Discard"), isDestructive: true))
        {
            return false;
        }

        _store.Delete(item.Id);
        Refresh();
        if (draft is { ServerFolder: { } folder, ServerUid: not null } && _accounts.Find(draft.AccountId) is { } account)
        {
            try
            {
                await _mail.DeleteDraftAsync(account, new ServerCopy(folder, draft.ServerUid));
            }
            catch (MailConnectionException)
            {
                // Serveur injoignable : la copie reste dans Brouillons, où elle peut être supprimée comme un mail.
            }
        }

        return true;
    }
}
