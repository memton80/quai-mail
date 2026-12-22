using System.Collections.ObjectModel;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using QuaiMail.Core.Accounts;
using QuaiMail.Core.Accounts.OAuth;
using QuaiMail.Core.Cache;
using QuaiMail.Core.Localization;
using QuaiMail.Core.Mail;
using QuaiMail.Core.Services;
using QuaiMail.Core.Storage;

namespace QuaiMail.Core.ViewModels;

/// <summary>
/// Volet de gauche : les comptes et leurs dossiers. Les dossiers en cache s'affichent tout de suite, puis chaque compte
/// est relu sur son serveur. Choisir un dossier affiche ses mails (<see cref="MessageListViewModel"/>) et le note dans
/// l'état de la fenêtre (<see cref="ShellViewModel"/>). Chaque compte se replie : ses dossiers quittent le volet
/// (<see cref="Items"/>) mais restent connus (compteurs, « Déplacer vers », notifications) ; l'état est gardé dans les
/// réglages.
/// </summary>
public sealed partial class MailboxViewModel : ObservableObject
{
    private readonly AccountStore _accounts;
    private readonly ICredentialStore _credentials;
    private readonly AccessTokens? _tokens;
    private readonly IMailService _mail;
    private readonly MailCache _cache;
    private readonly ShellViewModel _shell;
    private readonly IDialogService _dialogs;
    private readonly IStrings _strings;
    private readonly ILogger _logger;
    private readonly ISettingsService? _settings;
    private readonly Safety.BlockedSenders? _blocked;
    private readonly Safety.TrustedSenders? _trusted;
    private readonly Rules.RuleStore? _rules;
    private readonly HashSet<string> _collapsed;
    private List<NavItemViewModel> _all = [];
    /// <summary>Mails comparés au serveur dans chaque dossier du cache, les plus récents, à chaque synchronisation.</summary>
    private const int SyncLimit = 500;

    private readonly TimeProvider _time;
    private Task _showing = Task.CompletedTask;
    private Task _opening = Task.CompletedTask;
    private DateTimeOffset _lastSync;
    private bool _synchronizing;
    private bool _rebuilding;
    private bool _reopening;

    public MailboxViewModel(
        AccountStore accounts,
        ICredentialStore credentials,
        IMailService mail,
        MailCache cache,
        ShellViewModel shell,
        MessageListViewModel messages,
        ReaderViewModel reader,
        IDialogService dialogs,
        IStrings strings,
        ILogger<MailboxViewModel>? logger = null,
        AccessTokens? tokens = null,
        ISettingsService? settings = null,
        TimeProvider? time = null,
        Safety.BlockedSenders? blocked = null,
        Safety.TrustedSenders? trusted = null,
        Rules.RuleStore? rules = null)
    {
        _rules = rules;
        _blocked = blocked;
        _trusted = trusted;
        _time = time ?? TimeProvider.System;
        _tokens = tokens;
        _settings = settings;
        _collapsed = new HashSet<string>(settings?.Current.CollapsedAccounts ?? [], StringComparer.Ordinal);
        IsPaneCompact = settings?.Current.NavPaneCompact ?? false;
        _accounts = accounts;
        _credentials = credentials;
        _mail = mail;
        _cache = cache;
        _shell = shell;
        Messages = messages;
        Messages.FindAccount = accounts.Find;
        Reader = reader;
        _dialogs = dialogs;
        _strings = strings;
        _logger = logger ?? (ILogger)NullLogger.Instance;
        Messages.PropertyChanged += (_, e) =>
        {
            if (e.PropertyName == nameof(MessageListViewModel.SelectedMessage))
            {
                OnMessageSelected(Messages.SelectedMessage);
            }
        };
        Follow(Reader);
        Reader.IsCovered = _shell.ShowsDraft;
        _shell.PropertyChanged += (_, e) =>
        {
            if (e.PropertyName == nameof(ShellViewModel.ShowsDraft))
            {
                Reader.IsCovered = _shell.ShowsDraft;
            }
        };
    }

    private readonly List<ReaderViewModel> _readers = [];

    /// <summary>Volet de lecture, ou mail ouvert dans sa propre fenêtre : lu et étoile suivent, dans les deux sens.</summary>
    public void Follow(ReaderViewModel reader)
    {
        ArgumentNullException.ThrowIfNull(reader);
        _readers.Add(reader);
        reader.HeaderChanged += OnHeaderChanged;
    }

    /// <summary>Fenêtre de mail refermée.</summary>
    public void Unfollow(ReaderViewModel reader)
    {
        ArgumentNullException.ThrowIfNull(reader);
        _readers.Remove(reader);
        reader.HeaderChanged -= OnHeaderChanged;
    }

    /// <summary>Des mails ont quitté leur dossier (supprimés, déplacés, ici ou ailleurs) : leur fenêtre, s'ils en ont une, se ferme.</summary>
    public event EventHandler<IReadOnlyList<MessageItemViewModel>>? MessagesGone;

    /// <summary>Le mail montré par ce volet ou cette fenêtre, qu'il soit ou non dans la liste affichée.</summary>
    public MessageItemViewModel? RowOf(ReaderViewModel reader)
    {
        ArgumentNullException.ThrowIfNull(reader);
        return reader is { HasMessage: true, Account.Id: { } accountId, Folder: { } folder, Header: { } header }
            ? Messages.Find(accountId, folder, header.Uid) ?? new MessageItemViewModel(accountId, folder, header, _strings.Get("Draft_NoSubject"), _time.GetUtcNow())
            : null;
    }

    /// <summary>Lu ou étoile changé hors de la lecture : le mail affiché suit, et celui d'une fenêtre aussi.</summary>
    private void SyncReaders(string accountId, string folder, MessageHeader header)
    {
        foreach (var reader in _readers)
        {
            reader.SyncHeader(accountId, folder, header);
        }
    }

    /// <summary>Lignes affichées : la boîte unifiée, chaque compte, et les dossiers des comptes dépliés.</summary>
    public ObservableCollection<NavItemViewModel> Items { get; } = [];

    /// <summary>Toutes les lignes, dossiers des comptes repliés compris.</summary>
    public IReadOnlyList<NavItemViewModel> AllItems => _all;

    /// <summary>Rail d'icônes (volet réduit) : la boîte unifiée et chaque compte, sans leurs dossiers.</summary>
    public ObservableCollection<NavItemViewModel> RailItems { get; } = [];

    /// <summary>Ligne du rail qui correspond au dossier affiché (son compte, ou la boîte unifiée).</summary>
    public NavItemViewModel? SelectedRailItem =>
        SelectedItem is { } selected ? RailItems.FirstOrDefault(i => i.AccountId == selected.AccountId) : null;

    /// <summary>
    /// Volet de gauche réduit en rail d'icônes (bouton « menu »). Gardé dans les réglages : il est donc retrouvé au
    /// prochain lancement et après une mise à jour.
    /// </summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsPaneExpanded))]
    public partial bool IsPaneCompact { get; set; }

    public bool IsPaneExpanded => !IsPaneCompact;

    /// <summary>Réduit le volet en rail d'icônes, ou le redéploie.</summary>
    [RelayCommand]
    public void TogglePane() => IsPaneCompact = !IsPaneCompact;

    partial void OnIsPaneCompactChanged(bool value) => _settings?.Update(s => s.NavPaneCompact = value);

    public MessageListViewModel Messages { get; }

    /// <summary>Volet de lecture.</summary>
    public ReaderViewModel Reader { get; }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(SelectedRailItem))]
    public partial NavItemViewModel? SelectedItem { get; set; }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasNoAccount))]
    public partial bool HasAccounts { get; set; }

    public bool HasNoAccount => !HasAccounts;

    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(RefreshCommand))]
    public partial bool IsRefreshing { get; set; }

    /// <summary>Dernière erreur de connexion (un compte injoignable n'empêche pas les autres de s'afficher).</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasError))]
    public partial string? ErrorMessage { get; set; }

    public bool HasError => ErrorMessage is not null;

    /// <summary>Premier affichage : cache, sélection (restaurée après une mise à jour, sinon la première boîte de réception), puis serveurs.</summary>
    public async Task LoadAsync()
    {
        Rebuild();
        SelectInitial();
        await RefreshAsync(withList: false);
    }

    /// <summary>Actualiser (F5) : les dossiers de chaque compte, puis la liste affichée, relus sur le serveur.</summary>
    [RelayCommand(CanExecute = nameof(CanRefresh))]
    public Task RefreshAsync() => RefreshAsync(withList: true);

    /// <param name="withList">Relire aussi la liste affichée (inutile si elle vient d'être demandée).</param>
    private async Task RefreshAsync(bool withList)
    {
        IsRefreshing = true;
        ErrorMessage = null;
        var unreachable = new HashSet<string>(StringComparer.Ordinal);
        try
        {
            foreach (var account in _accounts.All)
            {
                try
                {
                    var folders = await _mail.GetFoldersAsync(account);
                    _cache.SaveFolders(account.Id, folders);
                }
                catch (MailConnectionException ex)
                {
                    unreachable.Add(account.Id);
                    ErrorMessage = _strings.Format("Mailbox_AccountError", account.Title, MailErrors.Describe(_strings, ex));
                }
            }

            Rebuild();
            var sorted = await CatchUpAsync(unreachable);
            if (SelectedItem is null)
            {
                SelectInitial();
            }
            else if (withList || sorted)
            {
                FollowServer(await Messages.RefreshAsync());
                if (withList)
                {
                    await SynchronizeOtherFoldersAsync(unreachable);
                }
            }
        }
        finally
        {
            _lastSync = _time.GetUtcNow();
            IsRefreshing = false;
        }
    }

    /// <summary>Synchronise si la dernière fois est plus ancienne que <paramref name="age"/> (retour au premier plan).</summary>
    public Task SynchronizeIfOlderThanAsync(TimeSpan age) =>
        _time.GetUtcNow() - _lastSync >= age ? SynchronizeAsync() : Task.CompletedTask;

    /// <summary>
    /// Synchronisation discrète, sans rien déranger : compteurs de tous les dossiers, liste affichée, puis lu / étoile /
    /// supprimés des autres dossiers déjà ouverts ici. Un serveur injoignable est ignoré jusqu'à la fois suivante.
    /// </summary>
    public async Task SynchronizeAsync()
    {
        if (_synchronizing || IsRefreshing || !HasAccounts)
        {
            return;
        }

        _synchronizing = true;
        _lastSync = _time.GetUtcNow();
        var unreachable = new HashSet<string>(StringComparer.Ordinal);
        try
        {
            foreach (var account in _accounts.All)
            {
                try
                {
                    ShowFolders(account.Id, await _mail.GetFoldersAsync(account));
                }
                catch (MailConnectionException)
                {
                    unreachable.Add(account.Id);
                }
            }

            await CatchUpAsync(unreachable);
            FollowServer(await Messages.RefreshAsync(quiet: true));
            await SynchronizeOtherFoldersAsync(unreachable);
        }
        finally
        {
            _synchronizing = false;
        }
    }

    /// <summary>Mails non lus examinés au plus dans chaque boîte de réception, après une absence.</summary>
    private const int CatchUpLimit = 200;

    /// <summary>
    /// Mails arrivés sans que Quai Mail les voie (il était fermé) : blocages et règles s'appliquent à ceux qui sont plus
    /// récents que le dernier vu, jamais aux plus anciens.
    /// </summary>
    /// <returns><c>true</c> si des mails ont été rangés ou marqués.</returns>
    private async Task<bool> CatchUpAsync(HashSet<string> unreachable)
    {
        if (_rules is not { } rules)
        {
            return false;
        }

        var changed = false;
        foreach (var account in _accounts.All.Where(a => !unreachable.Contains(a.Id)))
        {
            if (!rules.HasFor(account.Id) && _blocked is not { IsEmpty: false })
            {
                // Rien à ranger : le repère est oublié, pour qu'une règle créée plus tard ne vise pas les mails arrivés d'ici là.
                rules.SetMark(account.Id, null);
                continue;
            }

            try
            {
                var page = await _mail.GetMessagesAsync(account, "INBOX", 0, CatchUpLimit, ReadFilter.Unread);
                var last = rules.MarkOf(account.Id) is { } mark && mark.UidValidity == page.UidValidity ? mark.Uid : (uint?)null;
                var fresh = last is null ? [] : page.Messages.Where(m => m.Uid > last).ToList();
                var (kept, complete) = await SortIncomingAsync(account, fresh);
                if (fresh.Count(m => kept.All(k => k.Uid != m.Uid)) is var gone and > 0)
                {
                    AdjustUnread(account.Id, "INBOX", -gone);
                }

                changed |= !kept.SequenceEqual(fresh);
                if (complete)
                {
                    var newest = Math.Max(page.UidNext > 0 ? page.UidNext - 1 : 0, page.Messages.Select(m => m.Uid).DefaultIfEmpty().Max());
                    rules.SetMark(account.Id, new Rules.InboxMark(page.UidValidity, Math.Max(newest, last ?? 0)));
                }
            }
            catch (MailConnectionException)
            {
                // Rattrapé à la prochaine synchronisation.
            }
        }

        return changed;
    }

    /// <summary>
    /// Boîte de réception changée ailleurs, annoncé en direct par le serveur : mails lus, étoile, supprimés, et compteur.
    /// </summary>
    public async Task OnInboxChangedAsync(Account account)
    {
        ArgumentNullException.ThrowIfNull(account);
        const string inbox = "INBOX";
        try
        {
            var uids = _cache.GetCachedUids(account.Id, SyncLimit).GetValueOrDefault(inbox) ?? [];
            var states = await _mail.GetStatesAsync(account, inbox, uids);
            FollowServer(Messages.ShowStates(account.Id, inbox, states, _cache.ApplyStates(account.Id, inbox, uids, states)));
            if (states.Unread is { } unread)
            {
                SetUnread(account.Id, inbox, unread);
            }
        }
        catch (MailConnectionException)
        {
            // Rattrapé à la prochaine synchronisation.
        }
    }

    /// <summary>
    /// Dossiers du cache autres que celui affiché : ce qui a été lu, marqué ou supprimé ailleurs suit, pour que la
    /// recherche et l'affichage hors connexion soient justes.
    /// </summary>
    private async Task SynchronizeOtherFoldersAsync(HashSet<string> unreachable)
    {
        foreach (var account in _accounts.All.Where(a => !unreachable.Contains(a.Id)))
        {
            foreach (var (folder, uids) in _cache.GetCachedUids(account.Id, SyncLimit))
            {
                if (Messages.Shows(account.Id, folder))
                {
                    continue;
                }

                try
                {
                    var states = await _mail.GetStatesAsync(account, folder, uids);
                    _cache.ApplyStates(account.Id, folder, uids, states);
                    if (states.Unread is { } unread)
                    {
                        SetUnread(account.Id, folder, unread);
                    }
                }
                catch (MailConnectionException ex) when (ex.Error == MailError.Protocol)
                {
                    // Ce dossier seulement (disparu, refusé) : les autres suivent quand même.
                }
                catch (MailConnectionException)
                {
                    break;
                }
            }
        }
    }

    /// <summary>
    /// Dossiers relus en arrière-plan : seuls les compteurs changent, sauf si des dossiers ont été ajoutés, renommés ou
    /// supprimés (le volet est alors reconstruit).
    /// </summary>
    private void ShowFolders(string accountId, IReadOnlyList<MailFolderInfo> folders)
    {
        _cache.SaveFolders(accountId, folders);
        var shown = _all.Where(i => i.AccountId == accountId && !i.IsAccount).ToList();
        var sorted = FolderOrder.Sort(folders);
        if (!shown.Select(Identity).SequenceEqual(sorted.Select(f => (f.FullName, f.Role, f.CanSelect))))
        {
            Rebuild();
            return;
        }

        foreach (var (item, folder) in shown.Zip(sorted))
        {
            item.Unread = folder.Unread;
        }

        UpdateAccountUnread(accountId);
        UpdateInboxUnread();

        static (string, FolderRole, bool) Identity(NavItemViewModel item) => (item.Folder!.FullName, item.Role, item.CanSelect);
    }

    private void SetUnread(string accountId, string folder, int unread)
    {
        if (_all.FirstOrDefault(i => i.AccountId == accountId && i.Folder?.FullName == folder) is { } item && item.Unread != unread)
        {
            item.Unread = unread;
            UpdateAccountUnread(accountId);
            UpdateInboxUnread();
        }
    }

    /// <summary>Le mail ouvert suit la liste relue : lu / étoile à jour, ou fermé s'il a été supprimé depuis un autre appareil.</summary>
    private void FollowServer(IReadOnlyList<MessageItemViewModel> gone)
    {
        if (gone.Count > 0)
        {
            MessagesGone?.Invoke(this, gone);
        }

        foreach (var window in _readers.Where(r => !ReferenceEquals(r, Reader)))
        {
            if (window is { Account.Id: { } shownAccount, Folder: { } shownFolder, Uid: { } shownUid } && Messages.Find(shownAccount, shownFolder, shownUid) is { } shown)
            {
                window.SyncHeader(shownAccount, shownFolder, shown.Header);
            }
        }

        if (Reader is not { HasMessage: true, Account.Id: { } accountId, Folder: { } folder, Uid: { } uid })
        {
            return;
        }

        if (gone.Any(m => m.Key == (accountId, folder, uid)))
        {
            Reader.Clear();
            _shell.OpenMessageId = null;
        }
        else if (Messages.Find(accountId, folder, uid) is { } row)
        {
            Reader.SyncHeader(accountId, folder, row.Header);
        }
    }

    /// <summary>Compte tout juste ajouté (ou reconnecté) : affiché et sa boîte de réception choisie.</summary>
    public async Task OnAccountAddedAsync(Account account)
    {
        try
        {
            var folders = await _mail.GetFoldersAsync(account);
            _cache.SaveFolders(account.Id, folders);
        }
        catch (MailConnectionException ex)
        {
            ErrorMessage = _strings.Format("Mailbox_AccountError", account.Title, MailErrors.Describe(_strings, ex));
        }

        Rebuild();
        SelectedItem = InboxOf(account.Id) ?? SelectedItem;
    }

    /// <summary>Ce mail est dans le dossier Brouillons de son compte (double-clic : reprendre l'écriture).</summary>
    public bool IsDraft(MessageItemViewModel message) =>
        _all.Any(i => i.AccountId == message.AccountId && i.Role == FolderRole.Drafts && i.Folder?.FullName == message.Folder);

    /// <summary>Message fermé (envoyé, gardé, supprimé) : le dossier Brouillons ou Envoyés, s'il est affiché, est relu.</summary>
    public async Task OnMessageClosedAsync()
    {
        if (!IsRefreshing && SelectedItem is { IsUnified: false, Role: FolderRole.Drafts or FolderRole.Sent })
        {
            FollowServer(await Messages.RefreshAsync());
        }
    }

    /// <summary>Réponse ou transfert parti : la ligne du mail d'origine (s'il est affiché) et le cache le montrent.</summary>
    public void OnAnswered(AnsweredMail mail)
    {
        ArgumentNullException.ThrowIfNull(mail);
        _cache.MarkAnswered(mail);
        if (Messages.Find(mail.AccountId, mail.Folder, mail.Uid) is { } row)
        {
            row.Header = mail.Forwarded ? row.Header with { IsForwarded = true } : row.Header with { IsAnswered = true };
        }
    }

    /// <summary>
    /// Compte modifié (« Modifier ce compte ») : connexion refaite avec ses nouveaux réglages, volet et liste à jour. Une
    /// autre boîte (serveur de réception ou identifiant changé) : ce que le cache gardait de l'ancienne est oublié.
    /// </summary>
    public async Task OnAccountEditedAsync(Account before, Account after)
    {
        ArgumentNullException.ThrowIfNull(before);
        ArgumentNullException.ThrowIfNull(after);
        await _mail.DisconnectAsync(after.Id);
        Messages.UseAccount(after);
        Reader.UseAccount(after);
        if (!string.Equals(before.Imap.Host, after.Imap.Host, StringComparison.OrdinalIgnoreCase) || before.UserName != after.UserName)
        {
            _cache.RemoveAccount(after.Id);
            if (Reader.Account?.Id == after.Id)
            {
                Reader.Clear();
                _shell.OpenMessageId = null;
            }
        }

        Rebuild();
        await RefreshAsync();
    }

    /// <summary>Supprime un compte de Quai Mail (après confirmation) : réglages, mot de passe et cache. Rien n'est touché sur le serveur.</summary>
    public async Task<bool> RemoveAccountAsync(string accountId)
    {
        if (_accounts.Find(accountId) is not { } account)
        {
            return false;
        }

        var confirmed = await _dialogs.ConfirmAsync(
            _strings.Get("RemoveAccount_Title"),
            _strings.Format("RemoveAccount_Message", account.Title),
            _strings.Get("RemoveAccount_Confirm"),
            isDestructive: true);
        if (!confirmed)
        {
            return false;
        }

        await _mail.DisconnectAsync(accountId);
        _accounts.Remove(accountId);
        _credentials.Remove(accountId);
        _tokens?.Forget(accountId);
        _rules?.RemoveAccount(accountId);
        _cache.RemoveAccount(accountId);
        if (_collapsed.Remove(accountId))
        {
            SaveCollapsed();
        }

        _logger.LogInformation("Compte {Id} retiré de Quai Mail", accountId);

        if (Messages.AccountId == accountId)
        {
            Reader.Clear();
            Messages.Clear();
            _shell.SelectedAccountId = null;
            _shell.SelectedFolderPath = null;
            _shell.OpenMessageId = null;
        }

        Rebuild();
        if (SelectedItem is null)
        {
            SelectInitial();
        }

        return true;
    }

    /// <summary>
    /// Efface le cache local puis relit tout sur les serveurs : rien n'est perdu, le serveur est la référence.
    /// </summary>
    public async Task ClearCacheAsync()
    {
        var shown = Messages.AccountId is { } account && Messages.FolderName is { } folder ? (account, folder) : default;
        _cache.Clear();
        Messages.ForgetDetails();
        await RefreshAsync(withList: false);
        if (shown != default && _all.FirstOrDefault(i => i.Folder is { } f && (i.AccountId, f.FullName) == shown) is { } item
            && _accounts.Find(item.AccountId) is { } owner)
        {
            await ShowFolderAsync(owner, item.Folder!, item.Title);
        }
    }

    /// <summary>Replie ou déplie un compte (clic sur sa ligne, flèches gauche / droite).</summary>
    public void ToggleAccount(string accountId)
    {
        if (AccountLine(accountId) is { } account)
        {
            SetExpanded(accountId, !account.IsExpanded);
        }
    }

    /// <summary>
    /// Déplie (ses dossiers reviennent sous sa ligne) ou replie (ils quittent le volet) un compte, et garde ce choix dans
    /// les réglages. Le dossier affiché reste affiché, même replié.
    /// </summary>
    public void SetExpanded(string accountId, bool expanded)
    {
        if (AccountLine(accountId) is not { } account || account.IsExpanded == expanded)
        {
            return;
        }

        account.IsExpanded = expanded;
        if (expanded)
        {
            _collapsed.Remove(accountId);
            var index = Items.IndexOf(account) + 1;
            foreach (var folder in _all.Where(i => i.AccountId == accountId && !i.IsAccount))
            {
                Items.Insert(index++, folder);
            }
        }
        else
        {
            _collapsed.Add(accountId);
            for (var i = Items.Count - 1; i >= 0; i--)
            {
                if (Items[i].AccountId == accountId && !Items[i].IsAccount)
                {
                    Items.RemoveAt(i);
                }
            }
        }

        UpdateAccountUnread(accountId);
        SaveCollapsed();
    }

    /// <summary>Affiche la boîte de réception d'un compte (clic sur une notification), même si le compte est replié.</summary>
    public void ShowInbox(string accountId)
    {
        if (InboxOf(accountId) is { } inbox)
        {
            SelectedItem = inbox;
        }
    }

    /// <summary>
    /// Ouvre un mail précis (clic sur une notification) : son dossier s'il n'est pas déjà affiché (seul ou dans la boîte
    /// unifiée), puis lui. Terminé quand le mail est lisible.
    /// </summary>
    /// <returns><c>false</c> si le mail n'est plus là : son dossier est affiché quand même.</returns>
    public async Task<bool> OpenMessageAsync(string accountId, string folder, uint uid)
    {
        if (!Messages.Shows(accountId, folder))
        {
            if ((_all.FirstOrDefault(i => i.AccountId == accountId && i.Folder?.FullName == folder && i.CanSelect) ?? InboxOf(accountId)) is not { } item)
            {
                return false;
            }

            SelectedItem = item;
        }

        await _showing;
        if (Messages.IsFiltered)
        {
            await Messages.ApplyFilterAsync(ReadFilter.All);
        }

        if (Messages.Find(accountId, folder, uid) is null)
        {
            FollowServer(await Messages.RefreshAsync());
        }

        if (Messages.Find(accountId, folder, uid) is not { } row)
        {
            return false;
        }

        if (ReferenceEquals(Messages.SelectedMessage, row))
        {
            _shell.SetDraftAside();
        }
        else
        {
            Messages.SelectedMessage = row;
        }

        await _opening;
        return Reader.Uid == uid && Reader.Content is not null;
    }

    /// <summary>« Marquer comme lu » sur une notification : ces mails, affichés ou non.</summary>
    public async Task MarkReadAsync(string accountId, string folder, IReadOnlyList<uint> uids)
    {
        ArgumentNullException.ThrowIfNull(uids);
        var rows = uids.Select(uid => Messages.Find(accountId, folder, uid)).OfType<MessageItemViewModel>().ToList();
        await SetReadAsync(rows, read: true);
        var others = uids.Except(rows.Select(r => r.Uid)).ToList();
        if (others.Count == 0 || _accounts.Find(accountId) is not { } account)
        {
            return;
        }

        try
        {
            await _mail.SetFlagsAsync(account, folder, others, seen: true, flagged: null);
            await OnInboxChangedAsync(account);
        }
        catch (MailConnectionException ex)
        {
            ShowError(account, ex);
        }
    }

    /// <summary>Titre affiché d'un dossier : nom français des dossiers particuliers à la racine, sinon son nom.</summary>
    public string FolderTitle(MailFolderInfo folder) =>
        folder.Depth == 0 && folder.Role != FolderRole.None ? _strings.Get("Folder_" + folder.Role) : folder.Name;

    partial void OnSelectedItemChanged(NavItemViewModel? value)
    {
        if (_rebuilding || value is null)
        {
            return;
        }

        if (value.IsUnified)
        {
            if (_shell.SelectedAccountId != NavItemViewModel.UnifiedId)
            {
                _shell.OpenMessageId = null;
            }

            _shell.SelectedAccountId = NavItemViewModel.UnifiedId;
            _shell.SelectedFolderPath = "INBOX";
            Reader.Clear();
            _showing = Messages.ShowUnifiedAsync(_accounts.All, value.Title);
            return;
        }

        if (!value.CanSelect)
        {
            // Ligne d'un compte (ou dossier conteneur) : sa boîte de réception à la place.
            if (value.IsAccount && InboxOf(value.AccountId) is { } inbox)
            {
                SelectedItem = inbox;
            }

            return;
        }

        if (_accounts.Find(value.AccountId) is not { } account || value.Folder is not { } folder)
        {
            return;
        }

        if (_shell.SelectedAccountId != account.Id || _shell.SelectedFolderPath != folder.FullName)
        {
            _shell.OpenMessageId = null;
        }

        _shell.SelectedAccountId = account.Id;
        _shell.SelectedFolderPath = folder.FullName;
        _showing = ShowFolderAsync(account, folder, value.Title);
    }

    /// <summary>Affiche un dossier, puis rouvre le mail noté dans l'état de la fenêtre (après une mise à jour).</summary>
    private async Task ShowFolderAsync(Account account, MailFolderInfo folder, string title)
    {
        Reader.Clear();
        var toReopen = _shell.OpenMessageId;
        await Messages.ShowAsync(account, folder, title);
        if (toReopen is not null && Messages.FolderName == folder.FullName && Messages.SelectedMessage is null
            && Messages.Messages.FirstOrDefault(m => m.Uid.ToString(System.Globalization.CultureInfo.InvariantCulture) == toReopen) is { } message)
        {
            // Rouvert par Quai Mail, pas par l'utilisateur : un brouillon restauré reste devant.
            _reopening = true;
            try
            {
                Messages.SelectedMessage = message;
            }
            finally
            {
                _reopening = false;
            }
        }
    }

    /// <summary>
    /// Clic sur le mail déjà choisi (la sélection ne change pas) : s'il est caché par le message en cours d'écriture,
    /// celui-ci passe de côté.
    /// </summary>
    public void OnMessageTapped(MessageItemViewModel message)
    {
        if (ReferenceEquals(message, Messages.SelectedMessage) && Messages.SelectedMessages.Count <= 1)
        {
            _shell.SetDraftAside();
        }
    }

    private void OnMessageSelected(MessageItemViewModel? message)
    {
        if (message is null || _accounts.Find(message.AccountId) is not { } account)
        {
            return;
        }

        if (Reader.HasMessage && Reader.Uid == message.Uid && Reader.Account?.Id == account.Id && Reader.Folder == message.Folder)
        {
            return;
        }

        // Mail choisi pendant la rédaction : il s'affiche vraiment (le message en cours passe de côté, enregistré, et
        // « Reprendre » y revient) au lieu d'être marqué lu derrière la rédaction.
        if (!_reopening)
        {
            _shell.SetDraftAside();
        }

        _shell.OpenMessageId = message.Uid.ToString(System.Globalization.CultureInfo.InvariantCulture);
        _opening = Reader.ShowAsync(account, message.Folder, message.Header);
    }

    /// <summary>Lu / non lu changé : ligne de la liste, cache et compteur du dossier.</summary>
    private void OnHeaderChanged(object? sender, MessageChange change)
    {
        foreach (var other in _readers.Where(r => !ReferenceEquals(r, sender)))
        {
            other.SyncHeader(change.AccountId, change.Folder, change.Header);
        }

        if (Messages.UpdateHeader(change.AccountId, change.Folder, change.Header) is not { } previous || previous.IsRead == change.Header.IsRead)
        {
            return;
        }

        AdjustUnread(change.AccountId, change.Folder, change.Header.IsRead ? -1 : 1);
    }

    private void AdjustUnread(string accountId, string folder, int delta)
    {
        if (_all.FirstOrDefault(i => i.AccountId == accountId && i.Folder?.FullName == folder) is { } item)
        {
            item.Unread = Math.Max(0, item.Unread + delta);
            UpdateAccountUnread(accountId);
        }

        UpdateInboxUnread();
    }

    /// <summary>
    /// Non lus de toutes les boîtes de réception (comme la boîte unifiée, même avec un seul compte) : pastille sur
    /// l'icône de Quai Mail dans la barre des tâches.
    /// </summary>
    [ObservableProperty]
    public partial int InboxUnread { get; private set; }

    private void UpdateInboxUnread()
    {
        InboxUnread = _all.Where(i => !i.IsUnified && i.Role == FolderRole.Inbox && i.CanSelect).Sum(i => i.Unread);
        if (_all.FirstOrDefault(i => i.IsUnified) is { } unified)
        {
            unified.Unread = InboxUnread;
        }
    }

    /// <summary>Compte replié : sa ligne montre les non lus de ses dossiers (sans Indésirables ni Corbeille) ; déplié : rien.</summary>
    private void UpdateAccountUnread(string accountId)
    {
        if (AccountLine(accountId) is { } account)
        {
            var total = _all.Where(i => i.AccountId == accountId && i.CanSelect && i.Role is not (FolderRole.Junk or FolderRole.Trash)).Sum(i => i.Unread);
            account.AccountUnread = total;
            account.Unread = account.IsExpanded ? 0 : total;
        }
    }

    private NavItemViewModel? AccountLine(string accountId) =>
        _all.FirstOrDefault(i => i.IsAccount && i.AccountId == accountId);

    private void SaveCollapsed() =>
        _settings?.Update(s => s.CollapsedAccounts = [.. _collapsed.Order(StringComparer.Ordinal)]);

    /// <summary>
    /// Réception en direct : nouveaux mails ajoutés en tête de la liste affichée et aux compteurs.
    /// </summary>
    /// <returns>Les mails non lus parmi eux (pour une notification).</returns>
    public IReadOnlyList<MessageHeader> OnNewMail(Account account, IReadOnlyList<MessageHeader> messages)
    {
        Messages.InsertNewest(account.Id, "INBOX", messages);
        var unread = messages.Where(m => !m.IsRead).ToList();
        if (unread.Count > 0)
        {
            AdjustUnread(account.Id, "INBOX", unread.Count);
        }

        return unread;
    }

    /// <summary>
    /// Nouveaux mails, en direct : ceux des expéditeurs bloqués partent dans les indésirables, les autres vont dans la liste et
    /// les compteurs.
    /// </summary>
    /// <returns>Les mails non lus restés en boîte de réception (pour une notification).</returns>
    public async Task<IReadOnlyList<MessageHeader>> ReceiveAsync(Account account, IReadOnlyList<MessageHeader> messages)
    {
        ArgumentNullException.ThrowIfNull(account);
        ArgumentNullException.ThrowIfNull(messages);
        var (kept, complete) = await SortIncomingAsync(account, messages);
        if (complete && messages.Count > 0 && _rules?.MarkOf(account.Id) is { } mark)
        {
            _rules.SetMark(account.Id, mark with { Uid = Math.Max(mark.Uid, messages.Max(m => m.Uid)) });
        }

        return OnNewMail(account, kept);
    }

    /// <summary>Range les nouveaux mails d'une boîte de réception. Un échec ne perd rien : le mail reste où il est.</summary>
    /// <returns>Ceux qui restent en boîte de réception, du plus récent au plus ancien ; et si tout a pu être rangé.</returns>
    private async Task<(List<MessageHeader> Kept, bool Complete)> SortIncomingAsync(Account account, IReadOnlyList<MessageHeader> messages)
    {
        var complete = true;
        var kept = new List<MessageHeader>();
        var plans = new Dictionary<(string? Target, bool Read, bool Flag), List<MessageHeader>>();
        foreach (var message in messages)
        {
            if (PlanFor(account, message) is not { } plan)
            {
                kept.Add(message);
                continue;
            }

            if (!plans.TryGetValue(plan, out var group))
            {
                plans[plan] = group = [];
            }

            group.Add(message);
        }

        foreach (var ((target, read, flag), group) in plans)
        {
            var uids = group.Select(m => m.Uid).ToList();
            try
            {
                if (read || flag)
                {
                    await _mail.SetFlagsAsync(account, "INBOX", uids, seen: read ? true : null, flagged: flag ? true : null);
                }

                if (target is null)
                {
                    kept.AddRange(group.Select(m => m with { IsRead = m.IsRead || read, IsFlagged = m.IsFlagged || flag }));
                    continue;
                }

                await _mail.MoveAsync(account, "INBOX", uids, target);
                if (!read && group.Count(m => !m.IsRead) is var unread and > 0)
                {
                    AdjustUnread(account.Id, target, unread);
                }
            }
            catch (MailConnectionException ex)
            {
                _logger.LogInformation("Nouveaux mails non rangés ({Error})", ex.Error);
                kept.AddRange(group);
                complete = false;
            }
        }

        return ([.. kept.OrderByDescending(m => m.Uid)], complete);
    }

    /// <summary>
    /// Ce qui attend un nouveau mail : son dossier (<c>null</c> : il reste), marqué lu, étoile ; <c>null</c> s'il n'y a rien à
    /// faire. Expéditeur bloqué sans dossier Indésirables : marqué lu, donc sans notification.
    /// </summary>
    private (string? Target, bool Read, bool Flag)? PlanFor(Account account, MessageHeader message)
    {
        if (_blocked?.IsBlocked(message.FromAddress) == true)
        {
            var junk = FolderOf(account.Id, FolderRole.Junk)?.Folder?.FullName;
            return (junk, junk is null, false);
        }

        return _rules?.Match(account.Id, message) is { } rule ? (rule.TargetFolder == "INBOX" ? null : rule.TargetFolder, rule.MarkRead, rule.Flag) : null;
    }

    /// <summary>« Toujours ranger dans… » : proposé pour les mails d'un seul expéditeur.</summary>
    public bool CanAlwaysMove(IReadOnlyList<MessageItemViewModel> messages)
    {
        ArgumentNullException.ThrowIfNull(messages);
        return _rules is not null && SenderOf(messages) is not null && MoveTargets(messages).Count > 0;
    }

    /// <summary>Crée, après confirmation, une règle qui range les mails de cet expéditeur dans ce dossier ; ceux-ci y vont tout de suite.</summary>
    public async Task<bool> AlwaysMoveAsync(IReadOnlyList<MessageItemViewModel> messages, NavItemViewModel target)
    {
        ArgumentNullException.ThrowIfNull(target);
        if (!CanAlwaysMove(messages) || SenderOf(messages) is not { } address || target.Folder is not { } folder
            || !await _dialogs.ConfirmAsync(_strings.Format("Rules_AlwaysTitle", target.Title), _strings.Format("Rules_AlwaysMessage", address), _strings.Get("Rules_AlwaysConfirm")))
        {
            return false;
        }

        _rules!.Add(new Rules.MailRule { AccountId = target.AccountId, From = address, TargetFolder = folder.FullName });
        await MoveAsync(messages, target);
        return true;
    }

    /// <summary>« Bloquer cet expéditeur » : proposé pour les mails d'une seule adresse, qui n'est ni la vôtre, ni déjà bloquée.</summary>
    public bool CanBlock(IReadOnlyList<MessageItemViewModel> messages)
    {
        ArgumentNullException.ThrowIfNull(messages);
        return _blocked is { } blocked && SenderOf(messages) is { } address && !blocked.IsBlocked(address)
            && !_accounts.All.SelectMany(a => a.Senders).Any(s => Safety.TrustedSenders.NormalizeAddress(s.Address) == address);
    }

    private static string? SenderOf(IReadOnlyList<MessageItemViewModel> messages) =>
        messages.Select(m => Safety.TrustedSenders.NormalizeAddress(m.Header.FromAddress)).Distinct().ToList() is [{ } address] ? address : null;

    /// <summary>
    /// Bloque l'expéditeur de ces mails, après confirmation : eux, et tous les suivants, vont dans les indésirables. Il quitte
    /// aussi les expéditeurs sûrs.
    /// </summary>
    public async Task<bool> BlockSenderAsync(IReadOnlyList<MessageItemViewModel> messages)
    {
        if (!CanBlock(messages) || SenderOf(messages) is not { } address
            || !await _dialogs.ConfirmAsync(_strings.Format("Block_Title", address), _strings.Get("Block_Message"), _strings.Get("Block_Confirm"), isDestructive: true))
        {
            return false;
        }

        _blocked!.Block(address);
        _trusted?.Remove(address);
        await MarkJunkAsync([.. messages.Where(m => !IsJunk(m))]);
        return true;
    }

    /// <summary>Dossiers vers lesquels un mail peut être déplacé (même compte, sauf son dossier).</summary>
    public IReadOnlyList<NavItemViewModel> MoveTargets(MessageItemViewModel message) => MoveTargets([message]);

    /// <summary>
    /// Dossiers vers lesquels une sélection peut être déplacée : ceux de son compte, sauf le dossier d'où viennent
    /// tous ces mails ; aucun si elle mêle plusieurs comptes (boîte unifiée, recherche).
    /// </summary>
    public IReadOnlyList<NavItemViewModel> MoveTargets(IReadOnlyList<MessageItemViewModel> messages)
    {
        if (messages.Count == 0 || messages.Any(m => m.AccountId != messages[0].AccountId))
        {
            return [];
        }

        var folders = messages.Select(m => m.Folder).Distinct().ToList();
        return [.. _all.Where(i => i.AccountId == messages[0].AccountId && i.CanSelect && !(folders.Count == 1 && i.Folder!.FullName == folders[0]))];
    }

    /// <summary>Ces mails peuvent être déposés sur cette ligne du volet (glisser-déposer) : mêmes règles que « Déplacer vers ».</summary>
    public bool CanDrop(IReadOnlyList<MessageItemViewModel> messages, NavItemViewModel? target)
    {
        ArgumentNullException.ThrowIfNull(messages);
        return target?.Folder is not null && !target.IsUnified && MoveTargets(messages).Any(i => i.AccountId == target.AccountId && i.Folder!.FullName == target.Folder.FullName);
    }

    /// <summary>
    /// Supprimer : vers la corbeille du serveur ; s'il n'y en a pas, ou si le mail y est déjà, suppression définitive
    /// seulement après confirmation (« Annuler » par défaut).
    /// </summary>
    /// <returns><c>true</c> si le mail a quitté le dossier.</returns>
    public async Task<bool> DeleteAsync(MessageItemViewModel message) => await DeleteAsync([message]) == 1;

    /// <summary>
    /// Supprime une sélection (Ctrl+A, Maj / Ctrl + clic) : vers la corbeille de son compte, une commande par dossier ;
    /// les mails qui ne peuvent pas y aller (pas de corbeille, ou déjà dedans) ne sont supprimés pour de bon qu'après
    /// une seule confirmation pour eux tous (« Annuler » par défaut).
    /// </summary>
    /// <returns>Le nombre de mails qui ont quitté leur dossier.</returns>
    public async Task<int> DeleteAsync(IReadOnlyList<MessageItemViewModel> messages)
    {
        var moved = new List<Move>();
        var removed = 0;
        var forever = new List<(Account Account, string Folder, List<MessageItemViewModel> Items)>();
        foreach (var (account, folder, items) in Groups(messages))
        {
            try
            {
                if (!await _mail.MoveToTrashAsync(account, folder, Uids(items)))
                {
                    forever.Add((account, folder, items));
                    continue;
                }
            }
            catch (MailConnectionException ex)
            {
                ShowError(account, ex);
                continue;
            }

            Remember(moved, account, folder, FolderOf(account.Id, FolderRole.Trash), items);
            Removed(items);
            removed += items.Count;
        }

        OfferUndo(moved);
        if (forever.Count == 0)
        {
            return removed;
        }

        var all = forever.SelectMany(f => f.Items).ToList();
        var confirmed = await _dialogs.ConfirmAsync(
            _strings.Get("DeleteForever_Title"),
            all.Count == 1 ? _strings.Format("DeleteForever_Message", all[0].Subject) : _strings.Format("DeleteForever_MessageMany", all.Count),
            _strings.Get("DeleteForever_Confirm"),
            isDestructive: true);
        if (!confirmed)
        {
            return removed;
        }

        foreach (var (account, folder, items) in forever)
        {
            try
            {
                await _mail.DeletePermanentlyAsync(account, folder, Uids(items));
            }
            catch (MailConnectionException ex)
            {
                ShowError(account, ex);
                continue;
            }

            Removed(items);
            removed += items.Count;
        }

        return removed;
    }

    /// <summary>Déplace un mail vers un autre dossier de son compte.</summary>
    public async Task<bool> MoveAsync(MessageItemViewModel message, NavItemViewModel target) => await MoveAsync([message], target) == 1;

    /// <summary>Déplace une sélection vers un dossier de son compte (une commande par dossier d'origine).</summary>
    /// <returns>Le nombre de mails déplacés (ceux d'un autre compte ne bougent pas).</returns>
    public async Task<int> MoveAsync(IReadOnlyList<MessageItemViewModel> messages, NavItemViewModel target)
    {
        ArgumentNullException.ThrowIfNull(target);
        var done = new List<Move>();
        var moved = await MoveAsync(messages, target, done);
        OfferUndo(done);
        return moved;
    }

    private async Task<int> MoveAsync(IReadOnlyList<MessageItemViewModel> messages, NavItemViewModel target, List<Move> done)
    {
        if (target.Folder is not { } destination)
        {
            return 0;
        }

        var moved = 0;
        foreach (var (account, folder, items) in Groups(messages.Where(m => m.AccountId == target.AccountId && m.Folder != destination.FullName)))
        {
            try
            {
                await _mail.MoveAsync(account, folder, Uids(items), destination.FullName);
            }
            catch (MailConnectionException ex)
            {
                ShowError(account, ex);
                continue;
            }

            Remember(done, account, folder, target, items);
            Removed(items);
            if (items.Count(m => !m.IsRead) is var unread and > 0)
            {
                AdjustUnread(account.Id, destination.FullName, unread);
            }

            moved += items.Count;
        }

        return moved;
    }

    /// <summary>« Archiver » : hors de la boîte de réception, dans le dossier Archives de chaque compte.</summary>
    /// <returns>Le nombre de mails archivés.</returns>
    public Task<int> ArchiveAsync(IReadOnlyList<MessageItemViewModel> messages) => MoveToRoleAsync(messages, FolderRole.Archive);

    /// <summary>« Indésirable » : vers le dossier Indésirables (le filtre du fournisseur en tient compte).</summary>
    public Task<int> MarkJunkAsync(IReadOnlyList<MessageItemViewModel> messages) => MoveToRoleAsync(messages, FolderRole.Junk);

    /// <summary>« Ce n'est pas un indésirable » : retour en boîte de réception.</summary>
    public Task<int> NotJunkAsync(IReadOnlyList<MessageItemViewModel> messages) => MoveToRoleAsync(messages, FolderRole.Inbox);

    /// <summary>Ce mail est déjà dans les indésirables.</summary>
    public bool IsJunk(MessageItemViewModel message) =>
        _all.Any(i => i.AccountId == message.AccountId && i.Role == FolderRole.Junk && i.Folder?.FullName == message.Folder);

    private async Task<int> MoveToRoleAsync(IReadOnlyList<MessageItemViewModel> messages, FolderRole role)
    {
        var done = new List<Move>();
        var moved = 0;
        foreach (var group in messages.GroupBy(m => m.AccountId).ToList())
        {
            if (_accounts.Find(group.Key) is { } account && (FolderOf(account.Id, role) ?? await OfferFolderAsync(account, role)) is { } target)
            {
                moved += await MoveAsync([.. group], target, done);
            }
        }

        OfferUndo(done);
        return moved;
    }

    /// <summary>Des mails passés d'un dossier à un autre, et de quoi les retrouver.</summary>
    private sealed record Move(Account Account, string From, string To, string ToTitle, IReadOnlyList<string> MessageIds);

    private List<Move> _lastMoves = [];

    /// <summary>« 3 mails déplacés dans « Archives » » (bandeau avec « Annuler »), <c>null</c> s'il n'y a rien à annuler.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(CanUndoMove))]
    [NotifyCanExecuteChangedFor(nameof(UndoMoveCommand))]
    public partial string? MoveNotice { get; private set; }

    public bool CanUndoMove => MoveNotice is not null;

    private static void Remember(List<Move> moves, Account account, string from, NavItemViewModel? to, List<MessageItemViewModel> items)
    {
        if (to?.Folder is { } folder)
        {
            moves.Add(new Move(account, from, folder.FullName, to.Title, [.. items.Select(m => m.Header.MessageId)]));
        }
    }

    /// <summary>Seul le dernier déplacement s'annule, et seulement si chacun de ses mails peut être retrouvé (Message-Id).</summary>
    private void OfferUndo(List<Move> moves)
    {
        if (moves.Count == 0)
        {
            return;
        }

        var count = moves.Sum(m => m.MessageIds.Count);
        var known = moves.All(m => m.MessageIds.All(id => id.Length > 0));
        _lastMoves = known ? moves : [];
        MoveNotice = null;
        MoveNotice = !known ? null
            : count == 1 ? _strings.Format("Undo_MovedOne", moves[0].ToTitle)
            : _strings.Format("Undo_MovedMany", count, string.Join(", ", moves.Select(m => m.ToTitle).Distinct()));
    }

    /// <summary>Bandeau refermé (délai passé) : le déplacement ne s'annule plus d'un clic.</summary>
    public void DismissUndo()
    {
        _lastMoves = [];
        MoveNotice = null;
    }

    /// <summary>« Annuler » : les mails du dernier déplacement (ou de la dernière suppression) reviennent dans leur dossier.</summary>
    [RelayCommand(CanExecute = nameof(CanUndoMove))]
    public async Task UndoMoveAsync()
    {
        var moves = _lastMoves;
        DismissUndo();
        var missing = 0;
        foreach (var move in moves)
        {
            try
            {
                missing += move.MessageIds.Count - await _mail.MoveBackAsync(move.Account, move.To, move.MessageIds, move.From);
                ShowFolders(move.Account.Id, await _mail.GetFoldersAsync(move.Account));
            }
            catch (MailConnectionException ex)
            {
                ShowError(move.Account, ex);
            }
        }

        if (missing > 0)
        {
            ErrorMessage = _strings.Format("Undo_Missing", missing);
        }

        if (moves.Count > 0)
        {
            FollowServer(await Messages.RefreshAsync(quiet: true));
        }
    }

    private NavItemViewModel? FolderOf(string accountId, FolderRole role) =>
        _all.FirstOrDefault(i => i.AccountId == accountId && i.Role == role && i.CanSelect);

    /// <summary>Compte sans dossier Archives (ou Indésirables) : le créer sur le serveur, seulement avec l'accord de l'utilisateur.</summary>
    private async Task<NavItemViewModel?> OfferFolderAsync(Account account, FolderRole role)
    {
        if (role is not (FolderRole.Archive or FolderRole.Junk))
        {
            return null;
        }

        var name = _strings.Get("Folder_" + role);
        if (!await _dialogs.ConfirmAsync(_strings.Format("CreateFolder_Title", name), _strings.Format("CreateFolder_Message", account.Title, name), _strings.Get("CreateFolder_Confirm")))
        {
            return null;
        }

        try
        {
            await _mail.CreateFolderAsync(account, null, name);
            ShowFolders(account.Id, await _mail.GetFoldersAsync(account));
        }
        catch (MailConnectionException ex)
        {
            ShowError(account, ex);
        }

        return FolderOf(account.Id, role);
    }

    /// <summary>Un dossier ordinaire peut être renommé ou supprimé ; pas la boîte de réception, Envoyés, Corbeille…</summary>
    public static bool CanChange(NavItemViewModel item)
    {
        ArgumentNullException.ThrowIfNull(item);
        return item is { IsAccount: false, IsUnified: false, Role: FolderRole.None };
    }

    /// <summary>« Nouveau dossier… » : à la racine du compte (sur sa ligne), ou dans ce dossier.</summary>
    public async Task<bool> CreateFolderAsync(NavItemViewModel parent)
    {
        ArgumentNullException.ThrowIfNull(parent);
        if (parent.IsUnified || _accounts.Find(parent.AccountId) is not { } account)
        {
            return false;
        }

        var title = parent.IsAccount ? _strings.Get("NewFolder_Title") : _strings.Format("NewFolder_SubTitle", parent.Title);
        return await _dialogs.AskTextAsync(title, _strings.Get("NewFolder_Name"), string.Empty, _strings.Get("CreateFolder_Confirm")) is { } name
            && name.Trim().Length > 0
            && await ChangeFoldersAsync(account, () => _mail.CreateFolderAsync(account, parent.Folder?.FullName, name.Trim())) is not null;
    }

    /// <summary>« Renommer ce dossier… » : ses sous-dossiers suivent ; affiché, il le reste sous son nouveau nom.</summary>
    public async Task<bool> RenameFolderAsync(NavItemViewModel item)
    {
        if (!CanChange(item) || _accounts.Find(item.AccountId) is not { } account)
        {
            return false;
        }

        var folder = item.Folder!;
        var name = (await _dialogs.AskTextAsync(_strings.Format("RenameFolder_Title", item.Title), _strings.Get("NewFolder_Name"), folder.Name, _strings.Get("RenameFolder_Confirm")))?.Trim();
        if (string.IsNullOrEmpty(name) || name == folder.Name)
        {
            return false;
        }

        var shown = SelectedItem is { IsUnified: false, Folder: { } selected } && SelectedItem.AccountId == account.Id && (selected.FullName == folder.FullName || IsInside(selected, folder)) ? selected : null;
        var renamed = _all.Where(i => i.AccountId == account.Id && i.Folder is { } f && (f.FullName == folder.FullName || IsInside(f, folder))).Select(i => i.Folder!.FullName).ToList();
        if (await ChangeFoldersAsync(account, () => _mail.RenameFolderAsync(account, folder.FullName, name)) is not { } path)
        {
            return false;
        }

        foreach (var old in renamed)
        {
            _rules?.RenameFolder(account.Id, old, path + old[folder.FullName.Length..]);
        }

        if (shown is not null)
        {
            var now = path + shown.FullName[folder.FullName.Length..];
            SelectedItem = _all.FirstOrDefault(i => i.AccountId == account.Id && i.Folder?.FullName == now) ?? InboxOf(account.Id);
        }

        return true;
    }

    /// <summary>
    /// « Supprimer ce dossier… », après confirmation : ses mails vont d'abord dans la corbeille (pour de bon s'il n'y en a pas,
    /// ce que la question dit), puis le dossier, vide, est supprimé. Refusé s'il a des sous-dossiers.
    /// </summary>
    public async Task<bool> DeleteFolderAsync(NavItemViewModel item)
    {
        if (!CanChange(item) || _accounts.Find(item.AccountId) is not { } account)
        {
            return false;
        }

        var folder = item.Folder!;
        var title = _strings.Format("DeleteFolder_Title", item.Title);
        if (_all.Any(i => i.AccountId == account.Id && i.Folder is { } other && IsInside(other, folder)))
        {
            await _dialogs.ShowErrorAsync(title, _strings.Get("DeleteFolder_HasChildren"));
            return false;
        }

        try
        {
            var uids = folder.CanSelect ? await _mail.GetUidsAsync(account, folder.FullName, ReadFilter.All) : [];
            var hasTrash = FolderOf(account.Id, FolderRole.Trash) is not null;
            var message = uids.Count == 0 ? _strings.Get("DeleteFolder_Empty") : _strings.Format(hasTrash ? "DeleteFolder_Message" : "DeleteFolder_Forever", uids.Count);
            if (!await _dialogs.ConfirmAsync(title, message, _strings.Get("DeleteFolder_Confirm"), isDestructive: true))
            {
                return false;
            }

            if (uids.Count > 0 && !(hasTrash && await _mail.MoveToTrashAsync(account, folder.FullName, uids)))
            {
                if (hasTrash)
                {
                    // Corbeille annoncée mais introuvable : la question ne parlait pas d'effacer pour de bon.
                    return false;
                }

                await _mail.DeletePermanentlyAsync(account, folder.FullName, uids);
            }

            var deleted = await _mail.DeleteFolderAsync(account, folder.FullName);
            ShowFolders(account.Id, await _mail.GetFoldersAsync(account));
            if (!deleted)
            {
                await _dialogs.ShowErrorAsync(title, _strings.Get("DeleteFolder_NotEmpty"));
                FollowServer(await Messages.RefreshAsync(quiet: true));
                return false;
            }
        }
        catch (MailConnectionException ex)
        {
            ShowError(account, ex);
            return false;
        }

        _rules?.RemoveFolder(account.Id, folder.FullName);
        SelectedItem ??= InboxOf(account.Id);
        return true;
    }

    /// <summary>« Tout marquer comme lu » : tout le dossier, pas seulement les mails affichés ; ou toutes les boîtes de réception.</summary>
    /// <returns>Le nombre de mails marqués lus.</returns>
    public async Task<int> MarkAllReadAsync(NavItemViewModel item)
    {
        ArgumentNullException.ThrowIfNull(item);
        if (!item.CanSelect)
        {
            return 0;
        }

        var marked = 0;
        var places = _all.Where(i => item.IsUnified ? !i.IsUnified && i.Role == FolderRole.Inbox && i.CanSelect : ReferenceEquals(i, item) || (i.AccountId == item.AccountId && i.Folder == item.Folder)).ToList();
        foreach (var place in places)
        {
            if (_accounts.Find(place.AccountId) is not { } account)
            {
                continue;
            }

            var folder = place.Folder!.FullName;
            try
            {
                var uids = await _mail.GetUidsAsync(account, folder, ReadFilter.Unread);
                if (uids.Count == 0)
                {
                    SetUnread(account.Id, folder, 0);
                    continue;
                }

                await _mail.SetFlagsAsync(account, folder, uids, seen: true, flagged: null);
                _cache.MarkRead(account.Id, folder, uids);
                var read = uids.ToHashSet();
                var headers = Messages.Messages.Where(m => m.AccountId == account.Id && m.Folder == folder && read.Contains(m.Uid)).Select(m => m.Header with { IsRead = true }).ToList();
                Messages.UpdateHeaders(account.Id, folder, headers);
                foreach (var header in headers)
                {
                    SyncReaders(account.Id, folder, header);
                }

                SetUnread(account.Id, folder, 0);
                marked += uids.Count;
            }
            catch (MailConnectionException ex)
            {
                ShowError(account, ex);
            }
        }

        return marked;
    }

    /// <summary>« Vider » n'est proposé que pour la corbeille et les indésirables.</summary>
    public static bool CanEmpty(NavItemViewModel item)
    {
        ArgumentNullException.ThrowIfNull(item);
        return item is { CanSelect: true, Role: FolderRole.Trash or FolderRole.Junk };
    }

    /// <summary>
    /// « Vider la corbeille » (ou les indésirables), après confirmation : les mails comptés par la question sont supprimés pour
    /// de bon ; ceux qui arrivent entre-temps ne sont pas touchés.
    /// </summary>
    /// <returns>Le nombre de mails supprimés.</returns>
    public async Task<int> EmptyFolderAsync(NavItemViewModel item)
    {
        if (!CanEmpty(item) || _accounts.Find(item.AccountId) is not { } account)
        {
            return 0;
        }

        var folder = item.Folder!.FullName;
        try
        {
            var uids = await _mail.GetUidsAsync(account, folder, ReadFilter.All);
            if (uids.Count > 0)
            {
                if (!await _dialogs.ConfirmAsync(_strings.Format("EmptyFolder_Title", item.Title), _strings.Format("EmptyFolder_Message", uids.Count), _strings.Get("EmptyFolder_Confirm"), isDestructive: true))
                {
                    return 0;
                }

                await _mail.DeletePermanentlyAsync(account, folder, uids);
                var gone = uids.ToHashSet();
                Removed([.. Messages.Messages.Where(m => m.AccountId == account.Id && m.Folder == folder && gone.Contains(m.Uid))]);
                _cache.RemoveMessages(account.Id, folder, uids);
            }

            ShowFolders(account.Id, await _mail.GetFoldersAsync(account));
            if (Messages.Shows(account.Id, folder))
            {
                FollowServer(await Messages.RefreshAsync(quiet: true));
            }

            return uids.Count;
        }
        catch (MailConnectionException ex)
        {
            ShowError(account, ex);
            return 0;
        }
    }

    /// <summary>Change les dossiers d'un compte sur son serveur, puis relit leur liste.</summary>
    /// <returns>Le chemin rendu par le serveur, <c>null</c> en cas d'échec (affiché).</returns>
    private async Task<string?> ChangeFoldersAsync(Account account, Func<Task<string>> change)
    {
        try
        {
            var path = await change();
            ShowFolders(account.Id, await _mail.GetFoldersAsync(account));
            return path;
        }
        catch (MailConnectionException ex)
        {
            ShowError(account, ex);
            return null;
        }
    }

    /// <summary>Sous-dossier, à n'importe quelle profondeur (le séparateur, propre au serveur, précède le nom du dossier).</summary>
    private static bool IsInside(MailFolderInfo child, MailFolderInfo parent) =>
        child.Depth > parent.Depth && child.FullName.Length > child.Name.Length
        && child.FullName.StartsWith(parent.FullName + child.FullName[^(child.Name.Length + 1)], StringComparison.Ordinal);

    /// <summary>
    /// Marque lus (ou non lus) plusieurs mails d'un coup (clic droit sur une sélection) : une commande par dossier,
    /// puis les lignes, le cache, les compteurs et le mail ouvert suivent.
    /// </summary>
    /// <returns>Le nombre de mails changés (ceux qui l'étaient déjà ne sont pas redemandés au serveur).</returns>
    public async Task<int> SetReadAsync(IReadOnlyList<MessageItemViewModel> messages, bool read)
    {
        var changed = 0;
        foreach (var (account, folder, items) in Groups(messages.Where(m => m.IsRead != read)))
        {
            try
            {
                await _mail.SetFlagsAsync(account, folder, Uids(items), seen: read, flagged: null);
            }
            catch (MailConnectionException ex)
            {
                ShowError(account, ex);
                continue;
            }

            var headers = items.Select(m => m.Header with { IsRead = read }).ToList();
            var delta = Messages.UpdateHeaders(account.Id, folder, headers).Count(h => h.IsRead != read);
            if (delta > 0)
            {
                AdjustUnread(account.Id, folder, read ? -delta : delta);
            }

            foreach (var header in headers)
            {
                SyncReaders(account.Id, folder, header);
            }

            changed += items.Count;
        }

        return changed;
    }

    /// <summary>
    /// Pose ou retire l'étoile (clic sur l'étoile d'un mail, clic droit sur une sélection) : une commande par dossier, puis
    /// les lignes, le cache et le mail ouvert suivent.
    /// </summary>
    /// <returns>Le nombre de mails changés.</returns>
    public async Task<int> SetFlaggedAsync(IReadOnlyList<MessageItemViewModel> messages, bool flagged)
    {
        var changed = 0;
        foreach (var (account, folder, items) in Groups(messages.Where(m => m.IsFlagged != flagged)))
        {
            try
            {
                await _mail.SetFlagsAsync(account, folder, Uids(items), seen: null, flagged: flagged);
            }
            catch (MailConnectionException ex)
            {
                ShowError(account, ex);
                continue;
            }

            var headers = items.Select(m => m.Header with { IsFlagged = flagged }).ToList();
            Messages.UpdateHeaders(account.Id, folder, headers);
            foreach (var header in headers)
            {
                SyncReaders(account.Id, folder, header);
            }

            changed += items.Count;
        }

        return changed;
    }

    /// <summary>Mails groupés par compte et dossier (une commande au serveur par groupe) ; ceux d'un compte retiré sont écartés.</summary>
    private List<(Account Account, string Folder, List<MessageItemViewModel> Items)> Groups(IEnumerable<MessageItemViewModel> messages) =>
        [.. messages.Distinct()
            .GroupBy(m => (m.AccountId, m.Folder))
            .Select(g => (Account: _accounts.Find(g.Key.AccountId), g.Key.Folder, Items: g.ToList()))
            .Where(g => g.Account is not null)
            .Select(g => (g.Account!, g.Folder, g.Items))];

    private static List<uint> Uids(List<MessageItemViewModel> items) => [.. items.Select(m => m.Uid)];

    private void ShowError(Account account, MailConnectionException ex) =>
        ErrorMessage = _strings.Format("Mailbox_AccountError", account.Title, MailErrors.Describe(_strings, ex));

    /// <summary>Mails partis de leur dossier : volet de lecture, compteurs, liste et cache.</summary>
    private void Removed(IReadOnlyList<MessageItemViewModel> items)
    {
        if (Reader.HasMessage && items.Any(m => Reader.Uid == m.Uid && Reader.Folder == m.Folder && Reader.Account?.Id == m.AccountId))
        {
            Reader.Clear();
            _shell.OpenMessageId = null;
        }

        foreach (var group in items.Where(m => !m.IsRead).GroupBy(m => (m.AccountId, m.Folder)))
        {
            AdjustUnread(group.Key.AccountId, group.Key.Folder, -group.Count());
        }

        Messages.Remove(items);
        MessagesGone?.Invoke(this, items);
    }

    private bool CanRefresh() => !IsRefreshing;

    private NavItemViewModel? InboxOf(string accountId) =>
        _all.FirstOrDefault(i => i.AccountId == accountId && i.Role == FolderRole.Inbox && i.CanSelect)
        ?? _all.FirstOrDefault(i => i.AccountId == accountId && i.CanSelect);

    private void SelectInitial()
    {
        var restored = _all.FirstOrDefault(i =>
            i.CanSelect && i.AccountId == _shell.SelectedAccountId && i.Folder!.FullName == _shell.SelectedFolderPath);
        var first = _all.FirstOrDefault(i => i.IsAccount);
        SelectedItem = restored ?? _all.FirstOrDefault(i => i.IsUnified) ?? (first is null ? null : InboxOf(first.AccountId));
    }

    /// <summary>
    /// Reconstruit la liste depuis les comptes et le cache. Le dossier choisi reste choisi, sans recharger ses mails ;
    /// les comptes repliés le restent.
    /// </summary>
    private void Rebuild()
    {
        var selected = SelectedItem is { Folder: { } current } ? (SelectedItem.AccountId, current.FullName) : default;
        var items = new List<NavItemViewModel>();
        var accounts = _accounts.All;
        if (accounts.Count > 1)
        {
            var unread = accounts.Sum(a => _cache.GetFolders(a.Id).FirstOrDefault(f => f.Role == FolderRole.Inbox)?.Unread ?? 0);
            items.Add(NavItemViewModel.ForUnified(_strings.Get("Folder_Unified"), unread));
        }

        foreach (var account in accounts)
        {
            var browser = account.Auth != AccountAuth.Password;
            var line = NavItemViewModel.ForAccount(account.Id, account.Title, browser);
            line.IsExpanded = !_collapsed.Contains(account.Id);
            items.Add(line);
            foreach (var folder in FolderOrder.Sort(_cache.GetFolders(account.Id)))
            {
                items.Add(NavItemViewModel.ForFolder(account.Id, folder, FolderTitle(folder), browser));
            }
        }

        _all = items;
        foreach (var account in accounts)
        {
            UpdateAccountUnread(account.Id);
        }

        UpdateInboxUnread();

        _rebuilding = true;
        try
        {
            Items.Clear();
            foreach (var item in items.Where(i => i.IsAccount || !_collapsed.Contains(i.AccountId)))
            {
                Items.Add(item);
            }

            RailItems.Clear();
            foreach (var item in items.Where(i => i.IsAccount || i.IsUnified))
            {
                RailItems.Add(item);
            }

            SelectedItem = items.FirstOrDefault(i => i.Folder is { } f && (i.AccountId, f.FullName) == selected);
        }
        finally
        {
            _rebuilding = false;
        }

        OnPropertyChanged(nameof(SelectedRailItem));

        HasAccounts = accounts.Count > 0;
    }
}
