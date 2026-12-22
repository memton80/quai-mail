using System.Collections.ObjectModel;
using System.Globalization;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using QuaiMail.Core.Accounts;
using QuaiMail.Core.Drafts;
using QuaiMail.Core.Localization;
using QuaiMail.Core.Mail;
using QuaiMail.Core.Outbox;
using QuaiMail.Core.Services;

namespace QuaiMail.Core.ViewModels;

/// <summary>Une ligne de la boîte d'envoi.</summary>
/// <param name="CanAct">Faux pendant la remise au serveur : ni renvoyé, ni repris.</param>
public sealed record OutboxItem(string Id, string Subject, string Details, bool CanAct, string SendName, string EditName);

/// <summary>
/// Boîte d'envoi : messages pour lesquels l'utilisateur a cliqué sur Envoyer et qui attendent (serveur injoignable). Ils
/// partent dès que le serveur répond, tant que Quai Mail est ouvert ; un refus du serveur, ou une coupure pendant la
/// remise, arrête les essais et le dit. « Modifier » reprend le message dans la rédaction : il ne part plus.
/// </summary>
public sealed partial class OutboxViewModel : ObservableObject
{
    private static readonly TimeSpan[] Delays =
        [TimeSpan.FromSeconds(30), TimeSpan.FromMinutes(1), TimeSpan.FromMinutes(2), TimeSpan.FromMinutes(5), TimeSpan.FromMinutes(10)];

    private readonly OutboxStore _store;
    private readonly DraftStore _drafts;
    private readonly AccountStore _accounts;
    private readonly IMailService _mail;
    private readonly ComposerViewModel _composer;
    private readonly IDialogService _dialogs;
    private readonly IStrings _strings;
    private readonly TimeProvider _time;
    private readonly ILogger _logger;
    private bool _processing;

    public OutboxViewModel(
        OutboxStore store,
        DraftStore drafts,
        AccountStore accounts,
        IMailService mail,
        ComposerViewModel composer,
        IDialogService dialogs,
        IStrings strings,
        TimeProvider? time = null,
        ILogger<OutboxViewModel>? logger = null)
    {
        _store = store;
        _drafts = drafts;
        _accounts = accounts;
        _mail = mail;
        _composer = composer;
        _dialogs = dialogs;
        _strings = strings;
        _time = time ?? TimeProvider.System;
        _logger = logger ?? (ILogger)NullLogger.Instance;
        Title = string.Empty;
        Recover();
        Refresh();
        _composer.QueueChanged += (_, _) => Refresh();
    }

    /// <summary>Un message est parti : les dossiers Envoyés et Brouillons ont changé.</summary>
    public event EventHandler? Sent;

    public ObservableCollection<OutboxItem> Items { get; } = [];

    [ObservableProperty]
    public partial bool HasItems { get; private set; }

    /// <summary>« Boîte d'envoi (1) ».</summary>
    [ObservableProperty]
    public partial string Title { get; private set; }

    /// <summary>« Envoi de « Devis » dans 8 s… » (bandeau avec « Annuler »), <c>null</c> sinon.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(CanUndo))]
    public partial string? UndoText { get; private set; }

    public bool CanUndo => UndoText is not null;

    /// <summary>Un message n'est pas parti alors que la rédaction était fermée ou occupée : pourquoi (bandeau, à fermer).</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasNotice))]
    public partial string? Notice { get; set; }

    public bool HasNotice
    {
        get => Notice is not null;
        set
        {
            if (!value)
            {
                Notice = null;
            }
        }
    }

    private OutboxMessage? _undoable;

    /// <summary>Chaque seconde tant que <see cref="CanUndo"/> : le compte à rebours avance, puis le message part.</summary>
    public async Task TickAsync()
    {
        ShowUndo(_undoable);
        await ProcessAsync();
    }

    /// <summary>« Annuler » : le dernier message envoyé revient dans la rédaction, tel quel.</summary>
    [RelayCommand]
    public async Task UndoAsync()
    {
        if (_undoable is { } item)
        {
            await _composer.ResumeAsync(item.Id);
        }
    }

    /// <summary>Quai Mail se ferme : les messages encore annulables partent tout de suite.</summary>
    public Task FlushAsync() => ProcessAsync(item => item is { State: OutboxState.Waiting, Reason: OutboxReason.Undo });

    private void ShowUndo(OutboxMessage? item)
    {
        _undoable = item;
        UndoText = item is null ? null
            : _strings.Format(
                "Outbox_Undo",
                string.IsNullOrWhiteSpace(item.Subject) ? _strings.Get("Draft_NoSubject") : item.Subject.Trim(),
                Math.Max(0, (int)Math.Ceiling((item.SendAt - _time.GetUtcNow()).TotalSeconds)));
    }

    public void Refresh()
    {
        var all = _store.List();
        ShowUndo(all.LastOrDefault(i => i is { State: OutboxState.Waiting, Reason: OutboxReason.Undo }));

        // Un message qui part dans quelques secondes a son bandeau : la boîte d'envoi montre ceux qui attendent vraiment.
        Items.Clear();
        foreach (var item in all.Where(i => i.Reason != OutboxReason.Undo || i.State == OutboxState.Failed))
        {
            var subject = string.IsNullOrWhiteSpace(item.Subject) ? _strings.Get("Draft_NoSubject") : item.Subject.Trim();
            Items.Add(new OutboxItem(
                item.Id,
                subject,
                $"{item.To} · {Describe(item)}",
                item.State != OutboxState.Sending,
                _strings.Format("Outbox_SendName", subject),
                _strings.Format("Outbox_EditName", subject)));
        }

        HasItems = Items.Count > 0;
        Title = _strings.Format("Outbox_Title", Items.Count);
    }

    /// <summary>Envoie ce qui est dû (appelé toutes les quelques secondes par la fenêtre). Un message à la fois.</summary>
    public Task ProcessAsync() => ProcessAsync(item => item.State == OutboxState.Waiting && item.SendAt <= _time.GetUtcNow());

    /// <summary>La connexion revient : tout ce qui l'attendait part sans attendre le prochain essai.</summary>
    public Task OnNetworkBackAsync() => ProcessAsync(item => item is { State: OutboxState.Waiting, Reason: OutboxReason.Offline });

    /// <summary>« Envoyer maintenant », après confirmation si le message est peut-être déjà parti.</summary>
    public async Task SendNowAsync(OutboxItem row)
    {
        ArgumentNullException.ThrowIfNull(row);
        if (_store.Load(row.Id) is not { State: not OutboxState.Sending } item)
        {
            return;
        }

        if (item.MayHaveBeenSent && !await _dialogs.ConfirmAsync(
            _strings.Get("Outbox_ResendTitle"), _strings.Format("Outbox_ResendMessage", row.Subject), _strings.Get("Outbox_Resend"), isDestructive: true))
        {
            return;
        }

        await ProcessAsync(other => other.Id == item.Id && other.State != OutboxState.Sending);
    }

    /// <summary>« Modifier » : le message revient dans la rédaction, il ne partira pas sans un nouveau clic sur Envoyer.</summary>
    public Task<bool> EditAsync(OutboxItem row)
    {
        ArgumentNullException.ThrowIfNull(row);
        return _composer.ResumeAsync(row.Id);
    }

    /// <summary>
    /// Quitter alors que des messages attendent : l'utilisateur doit savoir qu'ils ne sont pas partis. Un message programmé
    /// n'est rappelé que s'il devait partir dans la journée.
    /// </summary>
    /// <returns><c>false</c> s'il préfère rester.</returns>
    public async Task<bool> ConfirmCloseAsync()
    {
        static bool IsScheduled(OutboxMessage item) => item is { Reason: OutboxReason.Scheduled, State: OutboxState.Waiting };
        var waiting = _store.List().Where(i => i.Reason != OutboxReason.Undo || i.State == OutboxState.Failed).ToList();
        if (waiting.Count(i => !IsScheduled(i)) is var stuck and > 0)
        {
            return await _dialogs.ConfirmAsync(_strings.Get("Outbox_CloseTitle"), _strings.Format("Outbox_CloseMessage", stuck), _strings.Get("Outbox_Close"));
        }

        var next = waiting.Where(IsScheduled).Select(i => (DateTimeOffset?)i.SendAt).Min();
        return next is not { } at || at - _time.GetUtcNow() > TimeSpan.FromHours(24)
            || await _dialogs.ConfirmAsync(_strings.Get("Outbox_CloseScheduledTitle"), _strings.Format("Outbox_CloseScheduled", at.ToLocalTime().ToString("g", CultureInfo.CurrentCulture)), _strings.Get("Outbox_Close"));
    }

    /// <summary>
    /// Au démarrage : une remise interrompue (arrêt brutal) est peut-être arrivée au serveur, elle n'est pas refaite toute
    /// seule ; un brouillon marqué en attente sans message dans la boîte d'envoi redevient un brouillon ordinaire.
    /// </summary>
    private void Recover()
    {
        var waiting = _store.List();
        foreach (var item in waiting.Where(i => i.State == OutboxState.Sending))
        {
            item.State = OutboxState.Failed;
            item.MayHaveBeenSent = true;
            Save(item);
        }

        foreach (var draft in _drafts.List().Where(d => d.IsQueued && waiting.All(i => i.Id != d.Id)))
        {
            draft.IsQueued = false;
            SaveDraft(draft);
        }
    }

    private async Task ProcessAsync(Func<OutboxMessage, bool> due)
    {
        if (_processing)
        {
            return;
        }

        _processing = true;
        try
        {
            foreach (var item in _store.List().Where(due).ToList())
            {
                // Repris dans la rédaction pendant qu'un autre partait : il ne part plus.
                if (_store.Load(item.Id) is { } current)
                {
                    await SendAsync(current);
                }
            }
        }
        finally
        {
            _processing = false;
            Refresh();
        }
    }

    private async Task SendAsync(OutboxMessage item)
    {
        if (_accounts.Find(item.AccountId) is not { } account || _store.LoadMail(item.Id) is not { } message)
        {
            item.State = OutboxState.Failed;
            item.Error = null;
            Save(item);
            return;
        }

        item.State = OutboxState.Sending;
        item.Attempts++;
        item.Error = null;
        item.MayHaveBeenSent = false;
        if (!Save(item))
        {
            // Sans cette note, un arrêt brutal pourrait le faire partir deux fois.
            return;
        }

        Refresh();
        var justSent = item.Reason == OutboxReason.Undo;
        SendOutcome outcome;
        try
        {
            message.Date = _time.GetLocalNow();
            outcome = await _mail.SendAsync(account, message);
        }
        catch (MailConnectionException ex)
        {
            item.State = ex.IsUnreachable ? OutboxState.Waiting : OutboxState.Failed;
            item.Reason = OutboxReason.Offline;
            item.Error = ex.Error;
            item.MayHaveBeenSent = ex.MayHaveBeenSent;
            item.SendAt = _time.GetUtcNow() + Delays[Math.Min(item.Attempts, Delays.Length) - 1];
            Save(item);
            if (justSent)
            {
                await ExplainAsync(item, ex);
            }

            return;
        }
        catch (Exception ex)
        {
            // Inattendu : rien ne dit que le message n'est pas parti.
            _logger.LogError(ex, "Message {Id} de la boîte d'envoi : erreur inattendue", item.Id);
            item.State = OutboxState.Failed;
            item.MayHaveBeenSent = true;
            Save(item);
            return;
        }

        _store.Remove(item.Id);
        _logger.LogInformation("Message {Id} de la boîte d'envoi envoyé", item.Id);
        await _composer.ForgetSentAsync(account, item.Id);
        _composer.ShowSentNotice(outcome);
        Sent?.Invoke(this, EventArgs.Empty);
    }

    /// <summary>
    /// L'utilisateur vient de cliquer sur Envoyer et croit le message parti : hors connexion, il est prévenu ; refusé, le
    /// message se rouvre avec l'explication (ou un bandeau, si un autre est déjà ouvert).
    /// </summary>
    private async Task ExplainAsync(OutboxMessage item, MailConnectionException error)
    {
        if (error.IsUnreachable)
        {
            _composer.SentMessage = _strings.Get("Composer_Queued");
            return;
        }

        var why = error.MayHaveBeenSent ? _strings.Get("Composer_MayHaveBeenSent") : MailErrors.Describe(_strings, error);
        if (!_composer.IsOpen && await _composer.ResumeAsync(item.Id))
        {
            _composer.ErrorMessage = why;
        }
        else
        {
            Notice = _strings.Format("Outbox_NotSent", string.IsNullOrWhiteSpace(item.Subject) ? _strings.Get("Draft_NoSubject") : item.Subject.Trim(), why);
        }
    }

    private string Describe(OutboxMessage item) => item switch
    {
        { State: OutboxState.Sending } => _strings.Get("Outbox_Sending"),
        { MayHaveBeenSent: true } => _strings.Get("Outbox_Uncertain"),
        { State: OutboxState.Failed, Error: { } error } => _strings.Format("Outbox_Failed", _strings.Get("MailError_" + error)),
        { State: OutboxState.Failed } => _strings.Get(_accounts.Find(item.AccountId) is null ? "Outbox_NoAccount" : "Outbox_Unreadable"),
        { Reason: OutboxReason.Scheduled } => _strings.Format("Outbox_Scheduled", item.SendAt.ToLocalTime().ToString("g", CultureInfo.CurrentCulture)),
        _ => _strings.Format("Outbox_Offline", item.SendAt.ToLocalTime().ToString("t", CultureInfo.CurrentCulture)),
    };

    private bool Save(OutboxMessage item)
    {
        try
        {
            _store.Save(item);
            return true;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            _logger.LogWarning("Message {Id} de la boîte d'envoi : état non noté ({Error})", item.Id, ex.GetType().Name);
            return false;
        }
    }

    private void SaveDraft(Draft draft)
    {
        try
        {
            _drafts.Save(draft);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            _logger.LogWarning("Brouillon {Id} non remis dans la liste ({Error})", draft.Id, ex.GetType().Name);
        }
    }
}
