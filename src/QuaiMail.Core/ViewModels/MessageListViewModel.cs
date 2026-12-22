using System.Collections.ObjectModel;
using System.Collections.Specialized;
using System.Globalization;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using QuaiMail.Core.Accounts;
using QuaiMail.Core.Cache;
using QuaiMail.Core.Localization;
using QuaiMail.Core.Mail;

namespace QuaiMail.Core.ViewModels;

/// <summary>
/// Liste des mails du dossier choisi : en-têtes seulement, par pages de <see cref="PageSize"/>, du plus récent au plus
/// ancien. Le cache s'affiche tout de suite, puis le serveur le remplace.
/// </summary>
public sealed partial class MessageListViewModel : ObservableObject
{
    public const int PageSize = 50;

    private readonly IMailService _mail;
    private readonly MailCache _cache;
    private readonly IStrings _strings;
    private readonly TimeProvider _time;
    private readonly ILogger _logger;
    private readonly Storage.ISettingsService? _settings;

    /// <summary>Mails dont le complément (aperçu, pièces jointes) a déjà été demandé : pas deux fois, même s'ils n'ont pas de texte.</summary>
    private readonly Dictionary<(string, string, uint), MessageDetails> _detailed = [];
    private CancellationTokenSource? _loading;
    private Account? _account;
    private MailFolderInfo? _folder;
    private int _total;
    private uint _uidValidity;
    private string? _folderTitle;

    public MessageListViewModel(
        IMailService mail,
        MailCache cache,
        IStrings strings,
        TimeProvider? time = null,
        ILogger<MessageListViewModel>? logger = null,
        Storage.ISettingsService? settings = null)
    {
        _settings = settings;
        Sort = settings?.Current.MessageSort ?? MessageSort.Newest;
        if (settings is not null)
        {
            settings.Changed += (_, _) => OnSettingsChanged();
        }

        _mail = mail;
        _cache = cache;
        _strings = strings;
        _time = time ?? TimeProvider.System;
        _logger = logger ?? (ILogger)NullLogger.Instance;
        Title = strings.Get("Pane_Messages");
        Messages.CollectionChanged += OnMessagesChanged;
        _conversations = new ConversationList(Messages);
        IsGrouped = settings?.Current.GroupConversations ?? false;
    }

    private readonly ConversationList _conversations;

    /// <summary>Lignes affichées : tous les mails, ou une ligne par conversation. <see cref="Messages"/> reste toujours complet.</summary>
    public ObservableCollection<MessageItemViewModel> Rows => _conversations.IsActive ? _conversations.Rows : Messages;

    /// <summary>« Grouper par conversation » (gardé dans les réglages). Les résultats d'une recherche ne sont jamais groupés.</summary>
    [ObservableProperty]
    public partial bool IsGrouped { get; set; }

    partial void OnIsGroupedChanged(bool value)
    {
        _settings?.Update(s => s.GroupConversations = value);
        FollowGrouping();
    }

    partial void OnIsSearchingChanged(bool value) => FollowGrouping();

    private void FollowGrouping()
    {
        var active = IsGrouped && !IsSearching;
        if (_conversations.IsActive == active)
        {
            return;
        }

        var selected = SelectedMessage;
        _conversations.IsActive = active;
        OnPropertyChanged(nameof(Rows));
        if (selected is not null && Messages.Contains(selected))
        {
            SelectedMessage = selected;
            _conversations.Reveal(selected);
        }
    }

    /// <summary>Déplie ou replie une conversation.</summary>
    public void ToggleConversation(MessageItemViewModel row) => _conversations.Toggle(row);

    /// <summary>Mails visés par une action (Suppr, menu, glisser) : une conversation repliée compte pour tous ses mails.</summary>
    public IReadOnlyList<MessageItemViewModel> WithConversations(IReadOnlyList<MessageItemViewModel> rows)
    {
        ArgumentNullException.ThrowIfNull(rows);
        return _conversations.IsActive ? [.. rows.SelectMany(_conversations.MembersOf).Distinct()] : rows;
    }

    public ObservableCollection<MessageItemViewModel> Messages { get; } = [];

    [ObservableProperty]
    public partial string Title { get; set; }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsEmpty))]
    [NotifyCanExecuteChangedFor(nameof(LoadMoreCommand))]
    public partial bool IsLoading { get; set; }

    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(LoadMoreCommand))]
    [NotifyPropertyChangedFor(nameof(SortNotice))]
    [NotifyPropertyChangedFor(nameof(HasSortNotice))]
    public partial bool HasMore { get; set; }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasError))]
    public partial string? ErrorMessage { get; set; }

    public bool HasError => ErrorMessage is not null;

    /// <summary>Dossier choisi, chargé, sans aucun mail.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsEmpty))]
    [NotifyPropertyChangedFor(nameof(CanFilter))]
    public partial bool HasFolder { get; set; }

    public bool IsEmpty => HasFolder && !IsLoading && Messages.Count == 0;

    /// <summary>
    /// Filtre lu / non lu du dossier affiché (recherché sur le serveur, page par page). Revient à « Tous » quand on
    /// change de dossier, comme Outlook : un dossier ne doit pas sembler vide à cause d'un filtre oublié.
    /// </summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsFiltered))]
    [NotifyPropertyChangedFor(nameof(IsFilterAll))]
    [NotifyPropertyChangedFor(nameof(IsFilterUnread))]
    [NotifyPropertyChangedFor(nameof(IsFilterRead))]
    [NotifyPropertyChangedFor(nameof(IsFilterFlagged))]
    [NotifyPropertyChangedFor(nameof(FilterLabel))]
    [NotifyPropertyChangedFor(nameof(EmptyTitle))]
    public partial ReadFilter Filter { get; set; }

    public bool IsFiltered => Filter != ReadFilter.All;

    public bool IsFilterAll => Filter == ReadFilter.All;

    public bool IsFilterUnread => Filter == ReadFilter.Unread;

    public bool IsFilterRead => Filter == ReadFilter.Read;

    public bool IsFilterFlagged => Filter == ReadFilter.Flagged;

    /// <summary>Texte du bouton de filtre : le filtre en cours, et l'ordre s'il n'est pas l'habituel.</summary>
    public string FilterLabel => _strings.Get(Filter switch
    {
        ReadFilter.Unread => "Filter_Unread",
        ReadFilter.Read => "Filter_Read",
        ReadFilter.Flagged => "Filter_Flagged",
        _ => "Filter_All",
    }) + Sort switch
    {
        MessageSort.Oldest => " · " + _strings.Get("Sort_Oldest"),
        MessageSort.Sender => " · " + _strings.Get("Sort_Sender"),
        MessageSort.Subject => " · " + _strings.Get("Sort_Subject"),
        MessageSort.Size => " · " + _strings.Get("Sort_Size"),
        _ => string.Empty,
    };

    /// <summary>Mails lus d'un coup pour un tri autre que « les plus récents » : une page ne suffirait pas à trier.</summary>
    internal const int SortedCount = 2000;

    /// <summary>Ordre de la liste (gardé dans les réglages). Une recherche reste triée par date.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(FilterLabel))]
    [NotifyPropertyChangedFor(nameof(SortNotice))]
    [NotifyPropertyChangedFor(nameof(HasSortNotice))]
    public partial MessageSort Sort { get; private set; }

    private int PageCount => Sort == MessageSort.Newest ? PageSize : SortedCount;

    /// <summary>« Tri des 2000 mails les plus récents » : tout le dossier n'a pas été lu.</summary>
    public string? SortNotice => Sort != MessageSort.Newest && HasMore ? _strings.Format("Sort_Partial", Messages.Count) : null;

    public bool HasSortNotice => SortNotice is not null;

    /// <summary>Entrée du menu « Trier » (nom d'une valeur de <see cref="MessageSort"/>).</summary>
    [RelayCommand]
    private Task ChangeSortAsync(string name) => Enum.TryParse<MessageSort>(name, out var sort) ? ApplySortAsync(sort) : Task.CompletedTask;

    /// <summary>Change l'ordre de la liste, le garde dans les réglages, et recharge le dossier affiché.</summary>
    public async Task ApplySortAsync(MessageSort sort)
    {
        if (sort == Sort)
        {
            return;
        }

        Sort = sort;
        _settings?.Update(s => s.MessageSort = sort);
        await ReloadAsync();
    }

    /// <summary>Ajoute une ligne à sa place : à la fin (ordre du serveur), ou selon le tri choisi.</summary>
    private void Place(MessageItemViewModel row)
    {
        var (low, high) = (Sort == MessageSort.Newest ? Messages.Count : 0, Messages.Count);
        while (low < high)
        {
            var middle = (low + high) / 2;
            if (MessageSorting.Compare(Messages[middle].Header, row.Header, Sort) <= 0)
            {
                low = middle + 1;
            }
            else
            {
                high = middle;
            }
        }

        Messages.Insert(low, row);
    }

    /// <summary>Message de la liste vide : « Aucun mail », ou « Aucun mail non lu / lu » avec un filtre.</summary>
    public string EmptyTitle => _strings.Get(Filter switch
    {
        ReadFilter.Unread => "Filter_NoUnread",
        ReadFilter.Read => "Filter_NoRead",
        ReadFilter.Flagged => "Filter_NoFlagged",
        _ => "Pane_NoMessagesTitle",
    });

    /// <summary>Le filtre s'applique au dossier (ou à la boîte unifiée) affiché, pas aux résultats d'une recherche.</summary>
    public bool CanFilter => HasFolder && !IsSearching;

    [RelayCommand]
    private Task ShowAllMessagesAsync() => ApplyFilterAsync(ReadFilter.All);

    [RelayCommand]
    private Task ShowUnreadOnlyAsync() => ApplyFilterAsync(ReadFilter.Unread);

    [RelayCommand]
    private Task ShowReadOnlyAsync() => ApplyFilterAsync(ReadFilter.Read);

    [RelayCommand]
    private Task ShowFlaggedOnlyAsync() => ApplyFilterAsync(ReadFilter.Flagged);

    /// <summary>Change le filtre et recharge le dossier affiché (le cache filtré d'abord, puis le serveur).</summary>
    public async Task ApplyFilterAsync(ReadFilter filter)
    {
        if (filter == Filter)
        {
            return;
        }

        Filter = filter;
        await ReloadAsync();
    }

    private async Task ReloadAsync()
    {
        if (IsSearching)
        {
            return;
        }

        if (_account is { } account && _folder is { } folder)
        {
            await ShowAsync(account, folder, _folderTitle ?? folder.Name);
        }
        else if (_unified.Count > 0)
        {
            await ShowUnifiedAsync(_unified, _folderTitle ?? string.Empty);
        }
    }

    /// <summary>Mail choisi dans la liste (ouvert dans le volet de lecture).</summary>
    [ObservableProperty]
    public partial MessageItemViewModel? SelectedMessage { get; set; }

    private IReadOnlyList<MessageItemViewModel> _selection = [];
    private bool _removing;

    /// <summary>
    /// Mails choisis dans la liste (clic, Ctrl+A, Maj ou Ctrl + clic). Un seul : c'est le mail ouvert ; plusieurs : le
    /// mail ouvert reste ouvert, et Suppr ou le clic droit agissent sur tous.
    /// </summary>
    public IReadOnlyList<MessageItemViewModel> SelectedMessages => _selection;

    /// <summary>
    /// Sélection de la liste changée (par la vue). Un seul mail choisi : il s'ouvre ; aucun : plus rien d'ouvert ;
    /// plusieurs : rien de neuf ne s'ouvre (Ctrl+A n'ouvre pas, donc ne marque pas lu, le premier mail venu).
    /// </summary>
    public void SetSelection(IEnumerable<MessageItemViewModel> selected)
    {
        _selection = [.. selected.Distinct()];

        // Pendant qu'une sélection quitte la liste, le dernier mail restant ne doit pas s'ouvrir (ni être marqué lu).
        if (_selection.Count <= 1 && !_removing)
        {
            SelectedMessage = _selection.Count == 1 ? _selection[0] : null;
        }
    }

    /// <summary>Mails visés par le clic droit sur <paramref name="clicked"/> : toute la sélection s'il en fait partie, sinon lui seul.</summary>
    public IReadOnlyList<MessageItemViewModel> TargetsOf(MessageItemViewModel clicked) =>
        WithConversations(_selection.Count > 1 && _selection.Contains(clicked) ? _selection : [clicked]);

    /// <summary>Mail choisi par le programme (liste rafraîchie, mail rouvert après une mise à jour) : il devient la sélection.</summary>
    partial void OnSelectedMessageChanged(MessageItemViewModel? value)
    {
        if (value is not null && !_selection.Contains(value))
        {
            _selection = [value];
        }
        else if (value is null && _selection.Count == 1)
        {
            _selection = [];
        }

        if (value is not null)
        {
            _conversations.Reveal(value);
        }
    }

    /// <summary>Mails retirés de la liste (ou liste vidée) : ils quittent aussi la sélection.</summary>
    private void OnMessagesChanged(object? sender, NotifyCollectionChangedEventArgs e)
    {
        if (_selection.Count == 0)
        {
            return;
        }

        if (e.Action == NotifyCollectionChangedAction.Reset)
        {
            _selection = [];
        }
        else if (e.OldItems is { Count: > 0 } removed)
        {
            _selection = [.. _selection.Where(m => !removed.Contains(m))];
        }
    }

    private bool ShowsPreviews => _settings?.Current.ShowPreviews == true;

    private MessageItemViewModel Row(string accountId, string folder, MessageHeader header, DateTimeOffset now) =>
        new(accountId, folder, header, _strings.Get("Draft_NoSubject"), now) { ShowPreview = ShowsPreviews };

    /// <summary>Réglage « Aperçu » changé : la liste affichée suit tout de suite.</summary>
    private void OnSettingsChanged()
    {
        var shown = ShowsPreviews;
        if (Messages.All(m => m.ShowPreview == shown))
        {
            return;
        }

        foreach (var row in Messages)
        {
            row.ShowPreview = shown;
        }

        _details = LoadDetailsAsync(_loading?.Token ?? CancellationToken.None);
    }

    /// <summary>Dernière lecture des compléments (les tests l'attendent).</summary>
    internal Task Details => _details;

    private Task _details = Task.CompletedTask;

    /// <summary>Compléments demandés à la fois : une longue liste triée ne lit pas le début de milliers de mails.</summary>
    private const int MaxDetails = 200;

    /// <summary>
    /// Aperçus et trombones manquants, lus après la liste pour ne pas la ralentir : par paquets, du haut vers le bas. Un
    /// confort : sans connexion, il ne se passe rien, et rien n'est affiché.
    /// </summary>
    private async Task LoadDetailsAsync(CancellationToken cancellationToken)
    {
        if (!ShowsPreviews)
        {
            return;
        }

        // Déjà lus, puis ligne refaite (retour dans le dossier, mails plus anciens) : remis sans rien redemander.
        foreach (var row in Messages.Where(m => m.Preview.Length == 0))
        {
            if (_detailed.TryGetValue(row.Key, out var known) && known.Preview.Length > 0)
            {
                Complete(row, known);
            }
        }

        try
        {
            foreach (var group in Messages.Where(m => m.Preview.Length == 0 && !_detailed.ContainsKey(m.Key)).Take(MaxDetails).GroupBy(m => (m.AccountId, m.Folder)).ToList())
            {
                var (accountId, folder) = group.Key;
                if ((_account?.Id == accountId ? _account : _unified.FirstOrDefault(a => a.Id == accountId) ?? FindAccount?.Invoke(accountId)) is not { } account)
                {
                    continue;
                }

                foreach (var chunk in group.Select(m => m.Uid).Chunk(PageSize))
                {
                    var details = await _mail.GetDetailsAsync(account, folder, chunk, cancellationToken);
                    cancellationToken.ThrowIfCancellationRequested();
                    foreach (var uid in chunk)
                    {
                        _detailed[(accountId, folder, uid)] = new MessageDetails(uid, string.Empty, false);
                    }

                    _cache.SaveDetails(accountId, folder, details);
                    foreach (var item in details)
                    {
                        _detailed[(accountId, folder, item.Uid)] = item;
                        if (Find(accountId, folder, item.Uid) is { } row)
                        {
                            Complete(row, item);
                        }
                    }
                }
            }
        }
        catch (Exception ex) when (ex is MailConnectionException or OperationCanceledException)
        {
            // Injoignable, ou un autre dossier a été choisi : complété à la prochaine lecture.
        }
    }

    private static void Complete(MessageItemViewModel row, MessageDetails details) =>
        row.Header = row.Header with { Preview = details.Preview, HasAttachments = details.HasAttachments };

    /// <summary>Cache vidé : aperçus et trombones sont à relire.</summary>
    internal void ForgetDetails() => _detailed.Clear();

    /// <summary>En-têtes relus sur le serveur (sans aperçu) complétés par ce que la liste affichait déjà.</summary>
    private List<MessageHeader> WithKnownDetails(string accountId, string folder, IEnumerable<MessageHeader> headers)
    {
        var known = Messages.Where(m => m.AccountId == accountId && m.Folder == folder && m.Preview.Length > 0).ToDictionary(m => m.Uid, m => m.Preview);
        return [.. headers.Select(h => h.Preview.Length == 0 && known.TryGetValue(h.Uid, out var preview) ? h with { Preview = preview } : h)];
    }

    /// <summary>Compte modifié : la vue affichée utilise ses nouveaux réglages.</summary>
    internal void UseAccount(Account account)
    {
        if (_account?.Id == account.Id)
        {
            _account = account;
        }

        _unified = [.. _unified.Select(a => a.Id == account.Id ? account : a)];
    }

    public string? AccountId => _account?.Id;

    public string? FolderName => _folder?.FullName;

    /// <summary>Affiche un dossier : le cache d'abord, puis la première page du serveur.</summary>
    public async Task ShowAsync(Account account, MailFolderInfo folder, string title)
    {
        var cancellation = Restart();
        if (_account?.Id != account.Id || _folder?.FullName != folder.FullName)
        {
            // Autre dossier : rien de choisi (un même UID n'y désigne pas le même mail), et plus de filtre.
            SelectedMessage = null;
            Filter = ReadFilter.All;
        }

        _account = account;
        _folder = folder;
        _unified = [];
        _folderTitle = title;
        _total = 0;
        IsSearching = false;
        SearchText = null;
        CanSearchServer = false;
        Title = title;
        HasFolder = true;
        ErrorMessage = null;
        HasMore = false;
        Replace(_cache.GetMessages(account.Id, folder.FullName, 0, PageCount, Filter));

        IsLoading = true;
        try
        {
            var page = await _mail.GetMessagesAsync(account, folder.FullName, 0, PageCount, Filter, cancellation.Token);
            if (cancellation.IsCancellationRequested)
            {
                return;
            }

            _total = page.Total;
            _uidValidity = page.UidValidity;
            _cache.SavePage(account.Id, folder.FullName, page, filter: Filter);
            Replace(WithKnownDetails(account.Id, folder.FullName, page.Messages));
            HasMore = page.Total > Messages.Count;
            _details = LoadDetailsAsync(cancellation.Token);
        }
        catch (MailConnectionException ex) when (!cancellation.IsCancellationRequested)
        {
            ErrorMessage = MailErrors.Describe(_strings, ex);
            HasMore = false;
        }
        catch (OperationCanceledException) when (cancellation.IsCancellationRequested)
        {
            // Un autre dossier a été choisi entre-temps.
        }
        finally
        {
            if (!cancellation.IsCancellationRequested)
            {
                IsLoading = false;
                OnPropertyChanged(nameof(IsEmpty));
            }
        }
    }

    /// <summary>
    /// Relit la liste affichée sur le serveur (F5, Actualiser) sans la vider : les nouveaux mails apparaissent, ceux qui
    /// ont disparu partent, lu / non lu et étoile suivent ; la sélection, le défilement et les pages déjà chargées
    /// restent. Les résultats d'une recherche ne bougent pas.
    /// </summary>
    /// <param name="quiet">
    /// Synchronisation en arrière-plan : ni barre de chargement, ni message d'erreur, et rien si un chargement est en cours.
    /// </param>
    /// <returns>Les mails que le serveur n'a plus (supprimés ou déplacés depuis un autre appareil).</returns>
    public async Task<IReadOnlyList<MessageItemViewModel>> RefreshAsync(bool quiet = false)
    {
        if (IsSearching || !HasFolder || (quiet && IsLoading))
        {
            return [];
        }

        var error = ErrorMessage;
        var cancellation = Restart();
        if (!quiet)
        {
            ErrorMessage = null;
            IsLoading = true;
        }

        try
        {
            var wanted = IsUnified ? await ReadUnifiedAgainAsync(cancellation.Token) : await ReadFolderAgainAsync(cancellation.Token);
            if (cancellation.IsCancellationRequested)
            {
                return [];
            }

            var gone = Merge(wanted);
            _details = LoadDetailsAsync(cancellation.Token);
            return gone;
        }
        catch (MailConnectionException ex) when (!cancellation.IsCancellationRequested)
        {
            ErrorMessage = MailErrors.Describe(_strings, ex);
            return [];
        }
        catch (OperationCanceledException) when (cancellation.IsCancellationRequested)
        {
            // Un autre dossier a été choisi entre-temps.
            return [];
        }
        finally
        {
            if (!cancellation.IsCancellationRequested)
            {
                if (quiet)
                {
                    // Un échec en arrière-plan ne s'affiche pas ; une erreur déjà affichée reste tant que rien n'a marché.
                    ErrorMessage = ErrorMessage is null ? null : error;
                }

                IsLoading = false;
                OnPropertyChanged(nameof(IsEmpty));
            }
        }
    }

    /// <summary>Ce dossier est affiché (seul, ou dans la boîte unifiée).</summary>
    public bool Shows(string accountId, string folder) =>
        !IsSearching && ((_account?.Id == accountId && _folder?.FullName == folder) || (folder == "INBOX" && _unified.Any(a => a.Id == accountId)));

    private async Task<List<(string AccountId, string Folder, MessageHeader Header)>> ReadFolderAgainAsync(CancellationToken cancellationToken)
    {
        if (_account is not { } account || _folder is not { } folder)
        {
            return [];
        }

        var page = await _mail.GetMessagesAsync(account, folder.FullName, 0, Math.Max(PageCount, Messages.Count), Filter, cancellationToken);
        cancellationToken.ThrowIfCancellationRequested();
        _total = page.Total;
        _uidValidity = page.UidValidity;
        _cache.SavePage(account.Id, folder.FullName, page, filter: Filter);
        HasMore = page.Total > page.Messages.Count;
        return [.. page.Messages.Select(h => (account.Id, folder.FullName, h))];
    }

    private async Task<List<(string AccountId, string Folder, MessageHeader Header)>> ReadUnifiedAgainAsync(CancellationToken cancellationToken)
    {
        var count = Math.Max(PageCount, Messages.Count);
        foreach (var account in _unified)
        {
            try
            {
                var page = await _mail.GetMessagesAsync(account, "INBOX", 0, count, Filter, cancellationToken);
                cancellationToken.ThrowIfCancellationRequested();
                _cache.SavePage(account.Id, "INBOX", page, filter: Filter);
                _sources[account.Id] = (new Queue<MessageHeader>(page.Messages), page.Messages.Count, page.Messages.Count < count || page.Messages.Count >= page.Total, page.UidValidity);
            }
            catch (MailConnectionException ex)
            {
                // Un compte injoignable garde ses mails déjà affichés.
                ErrorMessage = MailErrors.Describe(_strings, ex);
                var shown = Messages.Where(m => m.AccountId == account.Id).Select(m => m.Header).OrderByDescending(h => h.Date);
                _sources[account.Id] = (new Queue<MessageHeader>(shown), 0, true, 0);
            }
        }

        return TakeUnified(count);
    }

    /// <summary>
    /// Met la liste dans l'état <paramref name="wanted"/> en gardant les lignes déjà là : une ligne remplacée perdrait la
    /// sélection et le défilement.
    /// </summary>
    /// <returns>Les lignes parties (aucune avec un filtre : un mail lu quitte « Non lus » sans être supprimé).</returns>
    private List<MessageItemViewModel> Merge(List<(string AccountId, string Folder, MessageHeader Header)> wanted)
    {
        var rows = new Dictionary<(string, string, uint), MessageItemViewModel>();
        foreach (var row in Messages)
        {
            rows.TryAdd(row.Key, row);
        }

        using var update = _conversations.Defer();
        var keep = wanted.Select(w => (w.AccountId, w.Folder, w.Header.Uid)).ToHashSet();
        if (IsFiltered && SelectedMessage is { } open && rows.ContainsKey(open.Key) && keep.Add(open.Key))
        {
            // Le mail ouvert ne quitte pas la vue filtrée sous les yeux de l'utilisateur.
            var at = wanted.FindIndex(w => w.Header.Date < open.Header.Date);
            wanted.Insert(at < 0 ? wanted.Count : at, (open.AccountId, open.Folder, open.Header));
        }

        wanted = MessageSorting.Sort(wanted, w => w.Header, Sort);
        var gone = Messages.Where(m => !keep.Contains(m.Key)).ToList();
        RemoveRows(gone);

        var now = _time.GetUtcNow();
        for (var i = 0; i < wanted.Count; i++)
        {
            var (accountId, folder, header) = wanted[i];
            if (!rows.TryGetValue((accountId, folder, header.Uid), out var row))
            {
                Messages.Insert(i, Row(accountId, folder, header, now));
                continue;
            }

            if (header.Preview.Length == 0 && row.Preview.Length > 0)
            {
                header = header with { Preview = row.Preview };
            }

            if (row.Header != header)
            {
                row.Header = header;
            }

            if (!ReferenceEquals(Messages[i], row))
            {
                Messages.Move(Messages.IndexOf(row), i);
            }
        }

        return IsFiltered ? [] : gone;
    }

    /// <summary>Retire des lignes sans ouvrir celle qui resterait seule choisie.</summary>
    private void RemoveRows(IReadOnlyList<MessageItemViewModel> rows)
    {
        _removing = true;
        try
        {
            if (SelectedMessage is { } selected && rows.Contains(selected))
            {
                SelectedMessage = null;
            }

            foreach (var row in rows)
            {
                Messages.Remove(row);
            }
        }
        finally
        {
            _removing = false;
        }
    }

    /// <summary>Page suivante (mails plus anciens).</summary>
    [RelayCommand(CanExecute = nameof(CanLoadMore))]
    public async Task LoadMoreAsync()
    {
        if (IsUnified)
        {
            var unifiedCancellation = _loading ?? Restart();
            IsLoading = true;
            try
            {
                var next = await NextUnifiedPageAsync(unifiedCancellation.Token);
                using (_conversations.Defer())
                {
                    next.ForEach(Place);
                }

                OnPropertyChanged(nameof(SortNotice));

                _details = LoadDetailsAsync(unifiedCancellation.Token);
            }
            catch (OperationCanceledException) when (unifiedCancellation.IsCancellationRequested)
            {
            }
            finally
            {
                if (!unifiedCancellation.IsCancellationRequested)
                {
                    IsLoading = false;
                }
            }

            return;
        }

        if (_account is not { } account || _folder is not { } folder)
        {
            return;
        }

        var cancellation = _loading ?? Restart();
        IsLoading = true;
        try
        {
            // Avec un filtre, les mails lus entre-temps ici ne comptent plus dans la liste du serveur.
            var skip = Messages.Count(m => m.Header.Matches(Filter));
            var page = await _mail.GetMessagesAsync(account, folder.FullName, skip, PageCount, Filter, cancellation.Token);
            if (cancellation.IsCancellationRequested)
            {
                return;
            }

            _total = page.Total;
            _uidValidity = page.UidValidity;
            _cache.SavePage(account.Id, folder.FullName, page, skip, Oldest(account.Id), Filter);
            var known = Messages.Select(m => m.Uid).ToHashSet();
            var now = _time.GetUtcNow();
            using (_conversations.Defer())
            {
                foreach (var header in page.Messages.Where(h => known.Add(h.Uid)))
                {
                    Place(Row(account.Id, folder.FullName, header, now));
                }
            }

            HasMore = page.Messages.Count > 0 && _total > Messages.Count(m => m.Header.Matches(Filter));
            OnPropertyChanged(nameof(SortNotice));
            _details = LoadDetailsAsync(cancellation.Token);
        }
        catch (MailConnectionException ex) when (!cancellation.IsCancellationRequested)
        {
            ErrorMessage = MailErrors.Describe(_strings, ex);
        }
        catch (OperationCanceledException) when (cancellation.IsCancellationRequested)
        {
        }
        finally
        {
            if (!cancellation.IsCancellationRequested)
            {
                IsLoading = false;
            }
        }
    }

    /// <summary>
    /// Lu / non lu ou étoile changé à la lecture : la ligne et le cache suivent.
    /// </summary>
    /// <returns>L'en-tête d'avant, ou <c>null</c> si ce mail n'est pas dans la liste.</returns>
    public MessageHeader? UpdateHeader(string accountId, string folder, MessageHeader header) =>
        UpdateHeaders(accountId, folder, [header]) is [var previous] ? previous : null;

    /// <summary>
    /// Lu / non lu ou étoile changés sur plusieurs mails d'un même dossier (clic droit sur une sélection) : les lignes
    /// suivent, et le cache en une seule fois.
    /// </summary>
    /// <returns>Les en-têtes d'avant des mails trouvés dans la liste.</returns>
    public IReadOnlyList<MessageHeader> UpdateHeaders(string accountId, string folder, IReadOnlyList<MessageHeader> headers)
    {
        var rows = new Dictionary<uint, MessageItemViewModel>();
        foreach (var item in Messages.Where(m => m.AccountId == accountId && m.Folder == folder))
        {
            rows.TryAdd(item.Uid, item);
        }

        var previous = new List<MessageHeader>();
        var changed = new List<MessageHeader>();
        foreach (var header in headers)
        {
            if (rows.TryGetValue(header.Uid, out var item))
            {
                previous.Add(item.Header);
                item.Header = header;
                changed.Add(header);
            }
        }

        // Dossier affiché, boîte unifiée ou résultats de recherche : le cache suit dans tous les cas.
        var validity = _account?.Id == accountId && _folder?.FullName == folder ? _uidValidity : _cache.GetUidValidity(accountId, folder) ?? 0;
        if (changed.Count > 0 && validity != 0)
        {
            _cache.SaveMessages(accountId, folder, validity, changed);
        }

        _conversations.UpdateUnread();
        return previous;
    }

    public MessageItemViewModel? Find(string accountId, string folder, uint uid) =>
        Messages.FirstOrDefault(m => m.Uid == uid && m.AccountId == accountId && m.Folder == folder);

    /// <summary>Comptes mêlés dans la boîte de réception unifiée (vide sinon).</summary>
    private List<Account> _unified = [];
    private readonly Dictionary<string, (Queue<MessageHeader> Buffer, int Skip, bool Done, uint Validity)> _sources = [];

    public bool IsUnified => _unified.Count > 0;

    /// <summary>
    /// Boîte de réception unifiée : les boîtes de réception de tous les comptes, mêlées du plus récent au plus ancien,
    /// par pages (chaque compte est lu au fur et à mesure).
    /// </summary>
    public async Task ShowUnifiedAsync(IReadOnlyList<Account> accounts, string title)
    {
        var cancellation = Restart();
        if (_unified.Count == 0)
        {
            // On arrive d'un dossier (ou de rien) : plus de filtre.
            Filter = ReadFilter.All;
        }

        _account = null;
        _folder = null;
        _unified = [.. accounts];
        _sources.Clear();
        _folderTitle = title;
        IsSearching = false;
        SearchText = null;
        CanSearchServer = false;
        SelectedMessage = null;
        Title = title;
        HasFolder = true;
        ErrorMessage = null;
        HasMore = false;
        var now = _time.GetUtcNow();
        using (_conversations.Defer())
        {
            Messages.Clear();
            foreach (var (account, header) in accounts
                .SelectMany(a => _cache.GetMessages(a.Id, "INBOX", 0, PageCount, Filter).Select(h => (a, h)))
                .OrderByDescending(p => p.h.Date).Take(PageCount))
            {
                Place(Row(account.Id, "INBOX", header, now));
            }
        }

        IsLoading = true;
        try
        {
            foreach (var account in accounts)
            {
                _sources[account.Id] = (new Queue<MessageHeader>(), 0, false, 0);
            }

            if (Sort != MessageSort.Newest)
            {
                // Trié : tout d'un coup (dans la limite de SortedCount), et non page par page.
                var wanted = await ReadUnifiedAgainAsync(cancellation.Token);
                if (!cancellation.IsCancellationRequested)
                {
                    Merge(wanted);
                    _details = LoadDetailsAsync(cancellation.Token);
                }

                return;
            }

            var page = await NextUnifiedPageAsync(cancellation.Token);
            if (cancellation.IsCancellationRequested)
            {
                return;
            }

            using (_conversations.Defer())
            {
                Messages.Clear();
                page.ForEach(Messages.Add);
            }

            _details = LoadDetailsAsync(cancellation.Token);
        }
        catch (OperationCanceledException) when (cancellation.IsCancellationRequested)
        {
        }
        finally
        {
            if (!cancellation.IsCancellationRequested)
            {
                IsLoading = false;
                OnPropertyChanged(nameof(IsEmpty));
            }
        }
    }

    /// <summary>Page suivante de la boîte unifiée : on complète la réserve de chaque compte, puis on prend les plus récents.</summary>
    private async Task<List<MessageItemViewModel>> NextUnifiedPageAsync(CancellationToken cancellationToken)
    {
        foreach (var account in _unified)
        {
            var source = _sources[account.Id];
            if (source.Done || source.Buffer.Count >= PageSize)
            {
                continue;
            }

            try
            {
                // Avec un filtre, les mails de ce compte lus (ou remis non lus) ici ne comptent plus côté serveur.
                var changed = Filter == ReadFilter.All ? 0 : Messages.Count(m => m.AccountId == account.Id && !m.Header.Matches(Filter));
                var from = Math.Max(0, source.Skip - changed);
                var page = await _mail.GetMessagesAsync(account, "INBOX", from, PageSize, Filter, cancellationToken);
                _cache.SavePage(account.Id, "INBOX", page, from, Oldest(account.Id), Filter);
                foreach (var header in WithKnownDetails(account.Id, "INBOX", page.Messages))
                {
                    source.Buffer.Enqueue(header);
                }

                var skip = source.Skip + page.Messages.Count;
                _sources[account.Id] = (source.Buffer, skip, page.Messages.Count < PageSize || skip >= page.Total, page.UidValidity);
            }
            catch (MailConnectionException ex)
            {
                // Un compte injoignable n'empêche pas les autres de s'afficher.
                ErrorMessage = MailErrors.Describe(_strings, ex);
                _sources[account.Id] = (source.Buffer, source.Skip, true, source.Validity);
            }
        }

        var now = _time.GetUtcNow();
        return [.. TakeUnified(PageSize).Select(t => Row(t.AccountId, t.Folder, t.Header, now))];
    }

    /// <summary>Plus petit UID déjà lu pour ce compte dans la vue affichée (lignes et réserve), <c>null</c> s'il n'y en a pas.</summary>
    private uint? Oldest(string accountId)
    {
        var read = Messages.Where(m => m.AccountId == accountId).Select(m => m.Uid);
        if (_sources.TryGetValue(accountId, out var source) && IsUnified)
        {
            read = read.Concat(source.Buffer.Select(h => h.Uid));
        }

        return read.Select(uid => (uint?)uid).Min();
    }

    /// <summary>Les plus récents des réserves de tous les comptes, mêlés par date.</summary>
    private List<(string AccountId, string Folder, MessageHeader Header)> TakeUnified(int count)
    {
        var taken = new List<(string, string, MessageHeader)>();
        while (taken.Count < count)
        {
            var next = _unified.Where(a => _sources[a.Id].Buffer.Count > 0).OrderByDescending(a => _sources[a.Id].Buffer.Peek().Date).FirstOrDefault();
            if (next is null)
            {
                break;
            }

            taken.Add((next.Id, "INBOX", _sources[next.Id].Buffer.Dequeue()));
        }

        HasMore = _unified.Any(a => _sources[a.Id].Buffer.Count > 0 || !_sources[a.Id].Done);
        return taken;
    }

    /// <summary>
    /// Nouveaux mails arrivés (réception en direct) : ajoutés en tête si cette boîte de réception est affichée.
    /// </summary>
    public void InsertNewest(string accountId, string folder, IReadOnlyList<MessageHeader> headers)
    {
        if (!Shows(accountId, folder))
        {
            return;
        }

        using var update = _conversations.Defer();
        var now = _time.GetUtcNow();
        foreach (var header in headers.Where(h => h.Matches(Filter)).OrderBy(h => h.Date))
        {
            if (Find(accountId, folder, header.Uid) is null)
            {
                if (Sort == MessageSort.Newest)
                {
                    Messages.Insert(0, Row(accountId, folder, header, now));
                }
                else
                {
                    Place(Row(accountId, folder, header, now));
                }

                _total++;
            }
        }

        if (_account?.Id == accountId && _uidValidity != 0)
        {
            _cache.SaveMessages(accountId, folder, _uidValidity, headers);
        }

        OnPropertyChanged(nameof(IsEmpty));

        // La réception en direct ne donne ni l'aperçu, ni les pièces jointes.
        _details = LoadDetailsAsync(_loading?.Token ?? CancellationToken.None);
    }

    /// <summary>Mail déplacé ou supprimé : retiré de la liste (et du cache).</summary>
    public void Remove(MessageItemViewModel item) => Remove([item]);

    /// <summary>Mails déplacés ou supprimés (une sélection) : retirés de la liste, et du cache une fois par dossier.</summary>
    public void Remove(IReadOnlyList<MessageItemViewModel> items)
    {
        using var update = _conversations.Defer();
        _removing = true;
        try
        {
            if (SelectedMessage is { } selected && items.Contains(selected))
            {
                SelectedMessage = null;
            }

            foreach (var item in items)
            {
                if (Messages.Remove(item) && _total > 0)
                {
                    _total--;
                }
            }
        }
        finally
        {
            _removing = false;
        }

        foreach (var group in items.GroupBy(m => (m.AccountId, m.Folder)))
        {
            _cache.RemoveMessages(group.Key.AccountId, group.Key.Folder, [.. group.Select(m => m.Uid)]);
        }

        OnPropertyChanged(nameof(IsEmpty));
    }

    /// <summary>Recherche en cours (résultats affichés à la place du dossier).</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(CanFilter))]
    public partial bool IsSearching { get; set; }

    /// <summary>Texte cherché.</summary>
    [ObservableProperty]
    public partial string? SearchText { get; set; }

    /// <summary>
    /// La recherche peut aussi être faite sur les serveurs : dans tous les dossiers du compte affiché, ou de tous les
    /// comptes depuis la boîte de réception unifiée.
    /// </summary>
    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(SearchServerCommand))]
    public partial bool CanSearchServer { get; set; }

    /// <summary>« Dossier 3 sur 12 » pendant la recherche sur les serveurs, <c>null</c> sinon.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsSearchingServer))]
    public partial string? SearchProgress { get; set; }

    public bool IsSearchingServer => SearchProgress is not null;

    /// <summary>Résultats demandés à chaque dossier.</summary>
    private const int SearchLimit = 200;

    /// <summary>Compte d'un résultat de recherche (posé par <see cref="MailboxViewModel"/>).</summary>
    internal Func<string, Account?>? FindAccount { get; set; }

    /// <summary>Filtres de recherche : expéditeur (nom ou adresse), premier et dernier jour, avec pièce jointe.</summary>
    [ObservableProperty]
    public partial string? SearchFrom { get; set; }

    [ObservableProperty]
    public partial DateTimeOffset? SearchSince { get; set; }

    [ObservableProperty]
    public partial DateTimeOffset? SearchUntil { get; set; }

    [ObservableProperty]
    public partial bool SearchAttachments { get; set; }

    private MailSearch _search = new();

    /// <summary>Recherche en cours, filtres compris.</summary>
    internal MailSearch CurrentSearch => _search;

    /// <summary>« Effacer les filtres » : la recherche reprend avec son texte seul (ou s'arrête, sans texte).</summary>
    [RelayCommand]
    public Task ClearSearchFiltersAsync()
    {
        ResetSearchFilters();
        return IsSearching ? SearchAsync(SearchText ?? string.Empty) : Task.CompletedTask;
    }

    private void ResetSearchFilters()
    {
        SearchFrom = null;
        SearchSince = null;
        SearchUntil = null;
        SearchAttachments = false;
    }

    /// <summary>
    /// Recherche plein texte dans le cache (tous comptes et dossiers : en-têtes, et texte des mails déjà lus), avec les
    /// filtres choisis, affichée tout de suite, sans connexion ; puis les serveurs joignables confirment les résultats.
    /// Sans texte ni filtre, retour au dossier.
    /// </summary>
    public async Task SearchAsync(string text)
    {
        static DateOnly? Day(DateTimeOffset? date) => date is { } value ? DateOnly.FromDateTime(value.DateTime) : null;
        var search = new MailSearch
        {
            Text = (text ?? string.Empty).Trim(),
            From = (SearchFrom ?? string.Empty).Trim(),
            Since = Day(SearchSince),
            Until = Day(SearchUntil),
            WithAttachment = SearchAttachments,
        };
        if (search.IsEmpty)
        {
            await EndSearchAsync();
            return;
        }

        var cancellation = Restart();
        _search = search;
        SearchText = search.Text;
        IsSearching = true;
        HasMore = false;
        ErrorMessage = null;
        Title = DescribeSearch(search);
        Messages.Clear();
        SelectedMessage = null;
        var now = _time.GetUtcNow();
        var hits = _cache.Search(search, 200);
        foreach (var hit in hits)
        {
            Messages.Add(Row(hit.AccountId, hit.Folder, hit.Header, now));
        }

        HasFolder = true;
        SearchProgress = null;
        CanSearchServer = SearchedFolders().Count > 0;
        IsLoading = hits.Count > 0;
        OnPropertyChanged(nameof(IsEmpty));
        await ConfirmHitsAsync(hits, cancellation);
    }

    /// <summary>« Résultats pour « devis », de Léa, depuis le 01/12/2026, avec pièce jointe » : les filtres se voient toujours.</summary>
    private string DescribeSearch(MailSearch search)
    {
        var filters = new List<string>();
        if (search.From.Length > 0)
        {
            filters.Add(_strings.Format("Search_FilterFrom", search.From));
        }

        if (search.Since is { } since)
        {
            filters.Add(_strings.Format("Search_FilterSince", since.ToString("d", CultureInfo.CurrentCulture)));
        }

        if (search.Until is { } until)
        {
            filters.Add(_strings.Format("Search_FilterUntil", until.ToString("d", CultureInfo.CurrentCulture)));
        }

        if (search.WithAttachment)
        {
            filters.Add(_strings.Get("Search_FilterAttachment"));
        }

        var described = string.Join(", ", filters);
        return filters.Count == 0 ? _strings.Format("Search_Title", search.Text)
            : search.Text.Length == 0 ? _strings.Format("Search_TitleFiltersOnly", described)
            : _strings.Format("Search_TitleWithFilters", search.Text, described);
    }

    /// <summary>
    /// Résultats du cache confrontés au serveur (une demande par dossier) : un mail supprimé ou déplacé depuis un autre
    /// appareil quitte les résultats et le cache, lu et étoile suivent. Compte injoignable : ses résultats restent.
    /// </summary>
    private async Task ConfirmHitsAsync(IReadOnlyList<SearchHit> hits, CancellationTokenSource cancellation)
    {
        var unreachable = new HashSet<string>(StringComparer.Ordinal);
        try
        {
            foreach (var group in hits.GroupBy(h => (h.AccountId, h.Folder)))
            {
                var (accountId, folder) = group.Key;
                if (unreachable.Contains(accountId) || FindAccount?.Invoke(accountId) is not { } account)
                {
                    continue;
                }

                try
                {
                    var uids = group.Select(h => h.Header.Uid).ToList();
                    var states = await _mail.GetStatesAsync(account, folder, uids, cancellation.Token);
                    cancellation.Token.ThrowIfCancellationRequested();
                    ShowStates(accountId, folder, states, _cache.ApplyStates(accountId, folder, uids, states));
                }
                catch (MailConnectionException)
                {
                    unreachable.Add(accountId);
                }
            }
        }
        catch (OperationCanceledException) when (cancellation.IsCancellationRequested)
        {
            return;
        }

        if (!cancellation.IsCancellationRequested)
        {
            IsLoading = false;
            OnPropertyChanged(nameof(IsEmpty));
        }
    }

    /// <summary>Lignes d'un dossier mises dans l'état donné par le serveur ; celles des mails partis s'en vont.</summary>
    /// <returns>Les lignes parties.</returns>
    internal IReadOnlyList<MessageItemViewModel> ShowStates(string accountId, string folder, FolderStates states, IReadOnlyList<uint> gone)
    {
        using var update = _conversations.Defer();
        var left = Messages.Where(m => m.AccountId == accountId && m.Folder == folder && gone.Contains(m.Uid)).ToList();
        RemoveRows(left);
        var known = states.States.ToDictionary(s => s.Uid);
        foreach (var row in Messages.Where(m => m.AccountId == accountId && m.Folder == folder))
        {
            if (known.TryGetValue(row.Uid, out var state)
                && row.Header with { IsRead = state.IsRead, IsFlagged = state.IsFlagged, IsAnswered = state.IsAnswered, IsForwarded = state.IsForwarded } is var updated && updated != row.Header)
            {
                row.Header = updated;
            }
        }

        _total = Math.Max(0, _total - left.Count);
        _conversations.UpdateUnread();
        OnPropertyChanged(nameof(IsEmpty));
        return left;
    }

    /// <summary>
    /// Même recherche sur les serveurs (texte complet de tous les mails), dossier par dossier : les résultats s'ajoutent au
    /// fur et à mesure, à leur date. Un compte injoignable n'arrête pas les autres ; il reste proposé de recommencer.
    /// </summary>
    [RelayCommand(CanExecute = nameof(CanSearchServer))]
    public async Task SearchServerAsync()
    {
        var places = SearchedFolders();
        if (_search.IsEmpty || places.Count == 0)
        {
            return;
        }

        var search = _search;
        var cancellation = Restart();
        var unreachable = new HashSet<string>(StringComparer.Ordinal);
        var complete = true;
        IsLoading = true;
        ErrorMessage = null;
        CanSearchServer = false;
        try
        {
            for (var i = 0; i < places.Count; i++)
            {
                var (account, folder) = places[i];
                if (unreachable.Contains(account.Id))
                {
                    continue;
                }

                SearchProgress = _strings.Format("Search_Progress", i + 1, places.Count);
                try
                {
                    var found = await _mail.SearchAsync(account, folder, search, SearchLimit, cancellation.Token);
                    cancellation.Token.ThrowIfCancellationRequested();
                    AddFound(account.Id, folder, found);
                }
                catch (MailConnectionException ex) when (!cancellation.IsCancellationRequested)
                {
                    complete = false;
                    ErrorMessage = MailErrors.Describe(_strings, ex);
                    if (ex.Error != MailError.Protocol)
                    {
                        // Serveur injoignable : inutile d'essayer ses autres dossiers. Un seul dossier refusé : les autres suivent.
                        unreachable.Add(account.Id);
                    }
                }
            }

            CanSearchServer = !complete;
        }
        catch (OperationCanceledException) when (cancellation.IsCancellationRequested)
        {
        }
        finally
        {
            if (!cancellation.IsCancellationRequested)
            {
                SearchProgress = null;
                IsLoading = false;
                OnPropertyChanged(nameof(IsEmpty));
            }
        }
    }

    /// <summary>
    /// Dossiers où chercher : celui d'où la recherche est partie, puis la boîte de réception et les autres ; Indésirables et
    /// Corbeille en dernier.
    /// </summary>
    private List<(Account Account, string Folder)> SearchedFolders()
    {
        IReadOnlyList<Account> accounts = _account is { } one ? [one] : _unified;
        var places = new List<(Account, string)>();
        foreach (var account in accounts)
        {
            var folders = _cache.GetFolders(account.Id)
                .Where(f => f.CanSelect)
                .OrderBy(f => f.FullName == _folder?.FullName ? 0 : f.Role switch { FolderRole.Inbox => 1, FolderRole.Junk or FolderRole.Trash => 3, _ => 2 })
                .Select(f => f.FullName)
                .ToList();
            places.AddRange((folders.Count > 0 ? folders : [_folder?.FullName ?? "INBOX"]).Select(f => (account, f)));
        }

        return places;
    }

    /// <summary>
    /// Mails trouvés sur un serveur, chacun à sa date. Un mail déjà là n'est pas répété, même vu par un autre dossier
    /// (« Tous les messages » de Gmail montre aussi ceux de la boîte de réception).
    /// </summary>
    private void AddFound(string accountId, string folder, IReadOnlyList<MessageHeader> found)
    {
        var known = Messages.Where(m => m.AccountId == accountId && m.Header.MessageId.Length > 0).Select(m => m.Header.MessageId).ToHashSet(StringComparer.Ordinal);
        var now = _time.GetUtcNow();
        foreach (var header in found)
        {
            if (Find(accountId, folder, header.Uid) is { } row)
            {
                row.Header = header;
                continue;
            }

            if (header.MessageId.Length > 0 && !known.Add(header.MessageId))
            {
                continue;
            }

            var at = 0;
            while (at < Messages.Count && Messages[at].Header.Date >= header.Date)
            {
                at++;
            }

            Messages.Insert(at, Row(accountId, folder, header, now));
        }
    }

    /// <summary>Fin de la recherche : retour au dossier.</summary>
    public async Task EndSearchAsync()
    {
        if (!IsSearching)
        {
            return;
        }

        IsSearching = false;
        SearchText = null;
        CanSearchServer = false;
        SearchProgress = null;
        _search = new MailSearch();
        ResetSearchFilters();
        if (_account is { } account && _folder is { } folder)
        {
            await ShowAsync(account, folder, _folderTitle ?? folder.Name);
        }
        else if (_unified.Count > 0)
        {
            await ShowUnifiedAsync(_unified, _folderTitle ?? string.Empty);
        }
        else
        {
            Clear();
        }
    }

    /// <summary>Plus aucun dossier choisi (compte supprimé…).</summary>
    public void Clear()
    {
        Restart();
        _account = null;
        _folder = null;
        _unified = [];
        SelectedMessage = null;
        Filter = ReadFilter.All;
        Messages.Clear();
        Title = _strings.Get("Pane_Messages");
        HasFolder = false;
        HasMore = false;
        IsLoading = false;
        ErrorMessage = null;
    }

    private bool CanLoadMore() => HasMore && !IsLoading;

    private CancellationTokenSource Restart()
    {
        _loading?.Cancel();
        _loading?.Dispose();
        _loading = new CancellationTokenSource();
        return _loading;
    }

    private void Replace(IReadOnlyList<MessageHeader> headers)
    {
        var selected = SelectedMessage?.Uid;
        var now = _time.GetUtcNow();
        using (_conversations.Defer())
        {
            Messages.Clear();
            foreach (var header in MessageSorting.Sort(headers, h => h, Sort))
            {
                Messages.Add(Row(_account!.Id, _folder!.FullName, header, now));
            }
        }

        // Liste rafraîchie (cache puis serveur) : le mail ouvert reste choisi.
        SelectedMessage = selected is { } uid ? Find(_account!.Id, _folder!.FullName, uid) : null;
        OnPropertyChanged(nameof(IsEmpty));
    }
}
