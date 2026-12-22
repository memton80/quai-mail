using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.UI.Windowing;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;
using QuaiMail.App.Localization;
using QuaiMail.App.Services;
using QuaiMail.Core;
using QuaiMail.Core.Accounts;
using QuaiMail.Core.Localization;
using QuaiMail.Core.Mail;
using QuaiMail.Core.ViewModels;
using Windows.Graphics;
using Windows.System;

namespace QuaiMail.App;

/// <summary>Fenêtre principale : barre de titre, bandeau de mise à jour, trois volets (comptes et dossiers, liste, lecture).</summary>
public sealed partial class MainWindow : Window
{
    private readonly IServiceProvider _services;
    private readonly ILogger<MainWindow> _logger;
    private readonly DialogService _dialogs;
    private readonly Microsoft.UI.Dispatching.DispatcherQueueTimer _autoSave;
    private readonly Microsoft.UI.Dispatching.DispatcherQueueTimer _synchronize;
    private readonly IMailWatcher _watcher;
    private readonly INotifier _notifier;
    private readonly TaskbarBadge _badge;
    private readonly Core.Storage.ISettingsService _appSettings;
    private bool _isActive = true;
    private bool _badgeShown;

    // Fermeture : question en cours, puis fermeture accordée (brouillon gardé ou supprimé).
    private bool _closeRequested;
    private bool _closeAllowed;

    public MainWindow()
    {
        _services = App.Current.Services;
        Shell = _services.GetRequiredService<ShellViewModel>();
        Updates = _services.GetRequiredService<UpdateBannerViewModel>();
        Mailbox = _services.GetRequiredService<MailboxViewModel>();
        Composer = _services.GetRequiredService<ComposerViewModel>();
        Drafts = _services.GetRequiredService<DraftsViewModel>();
        Outbox = _services.GetRequiredService<OutboxViewModel>();
        _dialogs = _services.GetRequiredService<DialogService>();
        _logger = _services.GetRequiredService<ILogger<MainWindow>>();
        InitializeComponent();

        // Clic n'importe où sur la ligne d'un compte : replier / déplier (la liste a déjà traité le clic pour la sélection).
        NavList.AddHandler(UIElement.TappedEvent, new TappedEventHandler(OnNavTapped), true);

        // Clic sur le mail déjà choisi pendant la rédaction : la sélection ne change pas, mais le mail doit se montrer.
        MessageList.AddHandler(UIElement.TappedEvent, new TappedEventHandler(OnMessageTapped), true);
        _appSettings = _services.GetRequiredService<Core.Storage.ISettingsService>();
        (_navWidth, _listWidth) = (_appSettings.Current.NavPaneWidth, _appSettings.Current.ListPaneWidth);
        RootGrid.SizeChanged += (_, _) => ApplyPaneWidths();
        Mailbox.PropertyChanged += (_, e) =>
        {
            if (e.PropertyName == nameof(MailboxViewModel.SelectedItem))
            {
                DispatcherQueue.TryEnqueue(SyncNavSelection);
            }
            else if (e.PropertyName == nameof(MailboxViewModel.IsPaneCompact))
            {
                ApplyPaneMode();
            }
            else if (e.PropertyName == nameof(MailboxViewModel.InboxUnread))
            {
                UpdateBadge();
            }
        };
        ApplyPaneMode();
        Mailbox.Reader.Compose = Composer.NewFromLinkAsync;
        Mailbox.Reader.AnswerInvitation = answer => AnswerInvitationAsync(Mailbox.Reader, answer);
        Mailbox.Reader.Contacts = _services.GetRequiredService<Core.Contacts.ContactBook>();
        ReaderPane.WindowRequested += async (_, _) =>
        {
            if (Mailbox.RowOf(Mailbox.Reader) is { } message)
            {
                await ActAsync(() => OpenInWindowAsync(message), "Fenêtre de mail impossible à ouvrir");
            }
        };
        Mailbox.MessagesGone += (_, gone) =>
        {
            foreach (var message in gone)
            {
                if (_messageWindows.TryGetValue((message.AccountId, message.Folder, message.Uid), out var window))
                {
                    window.Close();
                }
            }
        };
        Composer.Closed += OnMessageClosed;
        Composer.OriginalAnswered += (_, mail) => Mailbox.OnAnswered(mail);
        _services.GetRequiredService<BackupViewModel>().Restored += async (_, _) => await ActAsync(() => Mailbox.RefreshAsync(), "Comptes restaurés non affichés");
        Outbox.Sent += OnMessageClosed;

        Title = AppInfo.DisplayName;
        ExtendsContentIntoTitleBar = true;
        SetTitleBar(AppTitleBar);
        AppWindow.TitleBar.PreferredHeightOption = TitleBarHeightOption.Tall;

        var icon = Path.Combine(AppContext.BaseDirectory, "Assets", "QuaiMail.ico");
        if (File.Exists(icon))
        {
            AppWindow.SetIcon(icon);
        }

        // Les boîtes de dialogue et sélecteurs de fichiers ont besoin de la fenêtre.
        _dialogs.Root = RootGrid;
        _services.GetRequiredService<FileDialogs>().WindowId = AppWindow.Id;
        _services.GetRequiredService<ThemeService>().Attach(this, RootGrid);

        AppWindow.Closing += OnClosing;
        Closed += (_, _) => ReaderPane.Shutdown();

        // Brouillon enregistré en local toutes les 5 secondes (et copié sur le serveur toutes les 30 s).
        _autoSave = DispatcherQueue.CreateTimer();
        _autoSave.Interval = TimeSpan.FromSeconds(5);
        _autoSave.Tick += async (_, _) =>
        {
            try
            {
                if (Composer.IsOpen)
                {
                    await Composer.AutoSaveAsync();
                }

                // Boîte d'envoi : ce qui est dû part (essais espacés si le serveur ne répond pas).
                if (Outbox.HasItems)
                {
                    await Outbox.ProcessAsync();
                }
            }
            catch (Exception ex)
            {
                _logger.LogWarning(ex, "Enregistrement automatique ou boîte d'envoi interrompus");
            }
        };
        _autoSave.Start();

        // Envoi annulable : compte à rebours chaque seconde, seulement pendant qu'il y en a un.
        var undo = DispatcherQueue.CreateTimer();
        undo.Interval = TimeSpan.FromSeconds(1);
        undo.Tick += (_, _) => _ = SynchronizeAsync(Outbox.TickAsync);
        void FollowUndo()
        {
            if (Outbox.CanUndo)
            {
                undo.Start();
            }
            else
            {
                undo.Stop();
            }
        }

        Outbox.PropertyChanged += (_, e) =>
        {
            if (e.PropertyName == nameof(OutboxViewModel.CanUndo))
            {
                FollowUndo();
            }
        };
        FollowUndo();

        // Suppression ou déplacement annulable : le bandeau reste dix secondes (relancé par l'action suivante).
        var undoMove = DispatcherQueue.CreateTimer();
        undoMove.Interval = TimeSpan.FromSeconds(10);
        undoMove.IsRepeating = false;
        undoMove.Tick += (_, _) => Mailbox.DismissUndo();
        Mailbox.PropertyChanged += (_, e) =>
        {
            if (e.PropertyName == nameof(MailboxViewModel.MoveNotice))
            {
                undoMove.Stop();
                if (Mailbox.CanUndoMove)
                {
                    undoMove.Start();
                }
            }
        };

        // Connexion revenue : la boîte d'envoi n'attend pas son prochain essai.
        System.Net.NetworkInformation.NetworkAvailabilityChangedEventHandler networkChanged = (_, e) =>
        {
            if (e.IsAvailable)
            {
                DispatcherQueue.TryEnqueue(() => _ = SynchronizeAsync(Outbox.OnNetworkBackAsync));
            }
        };
        System.Net.NetworkInformation.NetworkChange.NetworkAvailabilityChanged += networkChanged;
        Closed += (_, _) => System.Net.NetworkInformation.NetworkChange.NetworkAvailabilityChanged -= networkChanged;

        // Réception en direct : nouveaux mails dans la liste, les compteurs, et une notification si la fenêtre n'est pas au premier plan.
        _watcher = _services.GetRequiredService<IMailWatcher>();
        _notifier = _services.GetRequiredService<INotifier>();
        _watcher.NewMail += (_, e) => DispatcherQueue.TryEnqueue(() => OnNewMail(e));
        _watcher.InboxChanged += (_, e) => DispatcherQueue.TryEnqueue(() => _ = SynchronizeAsync(() => Mailbox.OnInboxChangedAsync(e.Account)));

        // Lu, étoile et suppressions faits ailleurs dans les autres dossiers : toutes les 5 minutes, et au retour au
        // premier plan. Discret : ni barre de chargement, ni message si un serveur ne répond pas.
        _synchronize = DispatcherQueue.CreateTimer();
        _synchronize.Interval = TimeSpan.FromMinutes(5);
        _synchronize.Tick += (_, _) => _ = SynchronizeAsync(Mailbox.SynchronizeAsync);
        _synchronize.Start();
        Activated += (_, e) =>
        {
            if (e.WindowActivationState != WindowActivationState.Deactivated)
            {
                UseForDialogs(RootGrid, AppWindow);
                _ = SynchronizeAsync(() => Mailbox.SynchronizeIfOlderThanAsync(TimeSpan.FromMinutes(2)));
            }
        };
        _notifier.Invoked += (_, activation) => DispatcherQueue.TryEnqueue(() => OnNotificationClicked(activation));
        var accounts = _services.GetRequiredService<AccountStore>();
        accounts.Changed += (_, _) => DispatcherQueue.TryEnqueue(() => _watcher.Watch(accounts.All));
        Activated += (_, e) => _isActive = e.WindowActivationState != WindowActivationState.Deactivated;

        // Pastille des non lus sur l'icône de la barre des tâches (comme Discord). Le bouton de la barre des tâches
        // n'existe qu'une fois la fenêtre affichée : premier dessin après la première activation.
        _badge = _services.GetRequiredService<TaskbarBadge>();
        _badge.Attach(WinRT.Interop.WindowNative.GetWindowHandle(this));
        _appSettings.Changed += (_, _) => DispatcherQueue.TryEnqueue(() => UpdateBadge());
        Activated += (_, _) =>
        {
            if (!_badgeShown)
            {
                _badgeShown = true;
                DispatcherQueue.TryEnqueue(Microsoft.UI.Dispatching.DispatcherQueuePriority.Low, () => UpdateBadge(force: true));
            }
        };
        Closed += async (_, _) =>
        {
            try
            {
                await _watcher.DisposeAsync();
            }
            catch (Exception)
            {
                // Fermeture au mieux.
            }
        };
        RestorePlacement();
        AppWindow.Changed += OnWindowChanged;
    }

    private bool _leaving;

    /// <summary>
    /// Dernier moment où la fenêtre existe encore, juste avant sa fermeture : sa place est notée, et plus rien ne la suit.
    /// Pendant sa destruction, Windows signale encore des changements ; l'interroger alors arrêterait Quai Mail brutalement.
    /// </summary>
    private void Leave()
    {
        if (_leaving)
        {
            return;
        }

        SavePlacement();
        foreach (var window in _messageWindows.Values.ToList())
        {
            window.Close();
        }

        _leaving = true;
        try
        {
            AppWindow.Changed -= OnWindowChanged;
            NavSplitter.ReleaseCursor();
            ListSplitter.ReleaseCursor();
        }
        catch (Exception ex)
        {
            _logger.LogWarning("Fermeture de la fenêtre ({Error})", ex.GetType().Name);
        }
    }

    /// <summary>Mails ouverts dans leur propre fenêtre.</summary>
    private readonly Dictionary<(string AccountId, string Folder, uint Uid), Views.MessageWindow> _messageWindows = [];

    /// <summary>Nombre de fenêtres de mail ouvertes (test de fumée).</summary>
    internal int MessageWindowCount => _messageWindows.Count;

    /// <summary>Ouvre un mail dans sa propre fenêtre (déjà ouverte : elle revient devant).</summary>
    internal async Task<Views.MessageWindow?> OpenInWindowAsync(MessageItemViewModel message)
    {
        var key = (message.AccountId, message.Folder, message.Uid);
        if (_messageWindows.TryGetValue(key, out var open))
        {
            open.Activate();
            return open;
        }

        if (_services.GetRequiredService<AccountStore>().Find(message.AccountId) is not { } account)
        {
            return null;
        }

        var reader = _services.GetRequiredService<Func<ReaderViewModel>>()();
        reader.Contacts = Mailbox.Reader.Contacts;
        reader.Compose = async (link, accountId) =>
        {
            Activate();
            return await Composer.NewFromLinkAsync(link, accountId);
        };
        reader.AnswerInvitation = answer => AnswerInvitationAsync(reader, answer);
        var window = _messageWindows[key] = new Views.MessageWindow(reader, _services);
        Mailbox.Follow(reader);
        window.Reader.ComposerOpened += (_, _) => Activate();
        window.Activated += (_, e) =>
        {
            if (e.WindowActivationState != WindowActivationState.Deactivated)
            {
                UseForDialogs(window.Root, window.AppWindow);
            }
        };
        window.Closed += (_, _) =>
        {
            _messageWindows.Remove(key);
            UseForDialogs(RootGrid, AppWindow);
            Mailbox.Unfollow(reader);
            reader.Detach();
        };
        window.Activate();
        await reader.ShowAsync(account, message.Folder, message.Header);
        return window;
    }

    /// <summary>Accepter, Peut-être, Refuser : la réponse s'ouvre dans la rédaction, prête à envoyer.</summary>
    private async Task AnswerInvitationAsync(ReaderViewModel reader, Core.Invitations.InvitationAnswer answer)
    {
        if (reader is { Content: { } content, Account: { } account } && await Composer.AnswerInvitationAsync(content, account, answer, reader.Folder))
        {
            Activate();
        }
    }

    /// <summary>Questions et sélecteurs de fichiers s'affichent dans la fenêtre où l'on travaille.</summary>
    private void UseForDialogs(FrameworkElement root, AppWindow window)
    {
        if (!_leaving)
        {
            _dialogs.Root = root;
            _services.GetRequiredService<FileDialogs>().WindowId = window.Id;
        }
    }

    private void OnWindowChanged(AppWindow sender, AppWindowChangedEventArgs args)
    {
        if (_leaving || !(args.DidPositionChange || args.DidSizeChange || args.DidPresenterChange))
        {
            return;
        }

        try
        {
            if (sender.Presenter is OverlappedPresenter { State: OverlappedPresenterState.Restored })
            {
                _normalBounds = new RectInt32(sender.Position.X, sender.Position.Y, sender.Size.Width, sender.Size.Height);
            }
        }
        catch (Exception ex)
        {
            _logger.LogWarning("Place de la fenêtre non suivie ({Error})", ex.GetType().Name);
        }
    }

    /// <summary>Place de la fenêtre quand elle n'est ni agrandie ni réduite (la seule qui vaille d'être notée).</summary>
    private RectInt32? _normalBounds;

    /// <summary>Fenêtre rouverte où elle était, toujours visible ; la première fois, taille habituelle.</summary>
    private void RestorePlacement()
    {
        try
        {
            if (_appSettings.Current.Window?.FitTo(Screens()) is { } placement)
            {
                AppWindow.MoveAndResize(new RectInt32(placement.X, placement.Y, placement.Width, placement.Height));
                if (placement.IsMaximized && AppWindow.Presenter is OverlappedPresenter presenter)
                {
                    presenter.Maximize();
                }

                _normalBounds = new RectInt32(placement.X, placement.Y, placement.Width, placement.Height);
                return;
            }
        }
        catch (Exception ex)
        {
            _logger.LogWarning("Place de la fenêtre non restaurée ({Error})", ex.GetType().Name);
        }

        ResizeForDpi(1240, 820);
    }

    /// <summary>Zones de travail des écrans, le principal d'abord.</summary>
    private static List<Core.Models.ScreenArea> Screens()
    {
        // Par indice : énumérer la liste rendue par FindAll échoue avec certaines versions du Windows App SDK.
        var all = DisplayArea.FindAll();
        var screens = new List<Core.Models.ScreenArea>();
        for (var i = 0; i < all.Count; i++)
        {
            var area = all[i].WorkArea;
            var screen = new Core.Models.ScreenArea(area.X, area.Y, area.Width, area.Height);
            screens.Insert(all[i].IsPrimary ? 0 : screens.Count, screen);
        }

        return screens;
    }

    /// <summary>Taille et position notées juste avant la fermeture (test de fumée compris).</summary>
    internal void SavePlacement()
    {
        try
        {
            if (_normalBounds is { } bounds)
            {
                var maximized = AppWindow.Presenter is OverlappedPresenter { State: OverlappedPresenterState.Maximized };
                _appSettings.Update(s => s.Window = new Core.Models.WindowPlacement(bounds.X, bounds.Y, bounds.Width, bounds.Height, maximized));
            }
        }
        catch (Exception ex)
        {
            _logger.LogWarning("Place de la fenêtre non notée ({Error})", ex.GetType().Name);
        }
    }

    /// <summary>Compte, dossier, mail ouvert, brouillon en cours.</summary>
    public ShellViewModel Shell { get; }

    /// <summary>Bandeau « nouvelle version disponible ».</summary>
    public UpdateBannerViewModel Updates { get; }

    /// <summary>Volet des comptes et dossiers.</summary>
    public MailboxViewModel Mailbox { get; }

    /// <summary>Message en cours d'écriture.</summary>
    public ComposerViewModel Composer { get; }

    /// <summary>Brouillons gardés sur cet ordinateur.</summary>
    public DraftsViewModel Drafts { get; }

    /// <summary>Messages en attente d'envoi.</summary>
    public OutboxViewModel Outbox { get; }

    /// <summary>Liste des mails du dossier choisi.</summary>
    public MessageListViewModel Messages => Mailbox.Messages;

    /// <summary>Volet de lecture (WebView2 verrouillée).</summary>
    internal Views.ReaderView Reader => ReaderPane;

    /// <summary>Rédaction (test de fumée).</summary>
    internal Views.ComposerView ComposerView => ComposerPane;

    /// <summary>La rédaction est devant le volet de lecture (test de fumée).</summary>
    internal bool IsComposerShown => ComposerPane.Visibility == Visibility.Visible;

    /// <summary>Contenu racine de la fenêtre (test de fumée).</summary>
    public FrameworkElement Root => RootGrid;

    /// <summary>Ligne en surbrillance dans le volet de gauche (test de fumée).</summary>
    internal object? NavSelection => NavList.SelectedItem;

    /// <summary>Ouvre les réglages (bouton du volet de gauche, test de fumée).</summary>
    internal Task ShowSettingsAsync() => _dialogs.ShowSettingsAsync(_services);

    /// <summary>Démarre la réception en direct (après le premier chargement des comptes), et ouvre le mail d'une notification qui attendait.</summary>
    internal void StartWatching()
    {
        _watcher.Watch(_services.GetRequiredService<AccountStore>().All);
        _mailboxReady = true;
        if (_waitingNotification is { } activation)
        {
            _waitingNotification = null;
            OnNotificationClicked(activation);
        }
    }

    private bool _mailboxReady;
    private NotificationActivation? _waitingNotification;

    private async Task SynchronizeAsync(Func<Task> action)
    {
        try
        {
            await action();
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "Synchronisation interrompue");
        }
    }

    private async void OnNewMail(NewMailEventArgs e)
    {
        try
        {
            var unread = await Mailbox.ReceiveAsync(e.Account, e.Messages);
            if (unread.Count > 0 && !_isActive && _appSettings.Current.ShowNotifications)
            {
                _notifier.Show(e.Account, unread);
            }
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Nouveaux mails non montrés");
        }
    }

    /// <summary>Nombre de non lus des boîtes de réception sur l'icône de la barre des tâches (réglage « Pastille »).</summary>
    private void UpdateBadge(bool force = false)
    {
        if (_badgeShown)
        {
            _badge.Show(Mailbox.InboxUnread, _appSettings.Current.ShowUnreadBadge, force);
        }
    }

    /// <summary>
    /// Clic sur une notification : la fenêtre revient sur le mail annoncé (ou sur la boîte de réception du compte s'il y en a
    /// plusieurs) ; « Répondre » ouvre en plus une réponse ; « Marquer comme lu » ne dérange pas la fenêtre.
    /// </summary>
    internal async void OnNotificationClicked(NotificationActivation activation)
    {
        if (!_mailboxReady)
        {
            // Quai Mail vient d'être lancé par cette notification : les comptes ne sont pas encore chargés.
            _waitingNotification = activation;
            return;
        }

        try
        {
            if (activation.Action == NotificationAction.MarkRead)
            {
                await Mailbox.MarkReadAsync(activation.AccountId, "INBOX", activation.Uids);
                return;
            }

            Activate();
            if (activation.Uid is not { } uid)
            {
                Mailbox.ShowInbox(activation.AccountId);
                return;
            }

            if (await Mailbox.OpenMessageAsync(activation.AccountId, "INBOX", uid) && activation.Action == NotificationAction.Reply
                && Mailbox.Reader is { Content: { } content, Account: { } account })
            {
                await Composer.ReplyAsync(content, account, all: false, Mailbox.Reader.Folder);
            }
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Notification sans effet");
        }
    }

    /// <summary>« Ajouter un compte » : formulaire, vérification, puis le compte apparaît avec sa boîte de réception ouverte.</summary>
    internal async Task<Account?> AddAccountAsync()
    {
        var editor = _services.GetRequiredService<AccountEditorViewModel>();
        if (await _dialogs.ShowAccountDialogAsync(editor) is { } account)
        {
            // Après une connexion dans le navigateur, Quai Mail revient au premier plan (si Windows le permet).
            Activate();
            await Mailbox.OnAccountAddedAsync(account);
            return account;
        }

        return null;
    }

    /// <summary>« Modifier ce compte… » : le même formulaire, rempli ; vérifié puis appliqué tout de suite.</summary>
    internal async Task<Account?> EditAccountAsync(string accountId)
    {
        if (_services.GetRequiredService<AccountStore>().Find(accountId) is not { } before)
        {
            return null;
        }

        var editor = _services.GetRequiredService<AccountEditorViewModel>();
        editor.Edit(before);
        if (await _dialogs.ShowAccountDialogAsync(editor) is not { } after)
        {
            return null;
        }

        await Mailbox.OnAccountEditedAsync(before, after);
        return after;
    }

    /// <summary>
    /// « Se reconnecter » (compte Gmail ou Outlook.com dont l'autorisation a expiré) : page de connexion dans le
    /// navigateur, puis le compte reprend (dossiers, réception en direct).
    /// </summary>
    internal async Task<bool> ReconnectAccountAsync(string accountId)
    {
        var accounts = _services.GetRequiredService<AccountStore>();
        if (accounts.Find(accountId) is not { } account)
        {
            return false;
        }

        var editor = _services.GetRequiredService<AccountEditorViewModel>();
        Mailbox.ErrorMessage = null;
        if (!await editor.ReconnectAsync(account))
        {
            Mailbox.ErrorMessage = _services.GetRequiredService<IStrings>().Format("Mailbox_AccountError", account.Title, editor.ErrorMessage ?? string.Empty);
            return false;
        }

        Activate();
        StartWatching();
        await Mailbox.OnAccountAddedAsync(account);
        return true;
    }

    /// <summary>Message fermé, envoyé, ou parti de la boîte d'envoi : Envoyés ou Brouillons, s'il est affiché, est relu.</summary>
    private async void OnMessageClosed(object? sender, EventArgs e)
    {
        try
        {
            await Mailbox.OnMessageClosedAsync();
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "Dossier non relu après la fermeture d'un message");
        }
    }

    /// <summary>
    /// Fermeture de la fenêtre (bouton, Alt+F4) : propose de garder le brouillon en cours, et prévient si des messages
    /// attendent dans la boîte d'envoi.
    /// </summary>
    private async void OnClosing(AppWindow sender, AppWindowClosingEventArgs args)
    {
        if (_closeAllowed || !(Shell.HasDraft || Outbox.HasItems || Outbox.CanUndo))
        {
            Leave();
            return;
        }

        args.Cancel = true;
        if (_closeRequested)
        {
            return;
        }

        _closeRequested = true;
        try
        {
            // Envoi encore annulable : l'utilisateur a cliqué sur Envoyer, il part maintenant (sinon à la prochaine ouverture).
            if (Outbox.CanUndo)
            {
                await Task.WhenAny(Outbox.FlushAsync(), Task.Delay(TimeSpan.FromSeconds(20)));
            }

            if (!await Outbox.ConfirmCloseAsync() || !await Shell.ConfirmCloseDraftAsync())
            {
                return;
            }

            // Gardé : aussi dans Brouillons du serveur (au mieux, sans faire attendre plus de 10 s).
            if (Shell.HasDraft)
            {
                await Task.WhenAny(Composer.SyncServerAsync(), Task.Delay(TimeSpan.FromSeconds(10)));
            }
        }
        catch (Exception ex)
        {
            // Quitter reste possible même si la question n'a pas pu être posée.
            _logger.LogError(ex, "Question avant fermeture impossible");
        }
        finally
        {
            _closeRequested = false;
        }

        _closeAllowed = true;
        Leave();
        Close();
    }

    /// <summary>
    /// Fermeture pour installer une mise à jour : le brouillon a déjà été proposé à « Garder » et l'état de la fenêtre
    /// noté ; l'installateur attend que Quai Mail se termine puis le relance.
    /// </summary>
    internal void CloseForUpdate()
    {
        // L'installateur arrête l'agent de notification et le relance une fois la mise à jour installée.
        if (_services.GetService<BackgroundAgent>() is { } agent)
        {
            agent.ClosingForUpdate = true;
        }

        _closeAllowed = true;
        Leave();
        Close();
    }

    /// <summary>Bouton du bandeau : mettre à jour (ou ouvrir la page de la release), ou annuler le téléchargement.</summary>
    private async void OnUpdateActionClick(object sender, RoutedEventArgs e)
    {
        try
        {
            await Updates.ActAsync();
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Mise à jour interrompue");
        }
    }

    private async void OnSettingsClick(object sender, RoutedEventArgs e)
    {
        try
        {
            await ShowSettingsAsync();
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Réglages impossibles à afficher");
        }
    }

    private async void OnNewMessageClick(object sender, RoutedEventArgs e)
    {
        try
        {
            await Composer.NewAsync(Mailbox.Messages.AccountId ?? Mailbox.SelectedItem?.AccountId);
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Nouveau message impossible");
        }
    }

    private async void OnAddAccountClick(object sender, RoutedEventArgs e)
    {
        try
        {
            await AddAccountAsync();
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Ajout de compte interrompu");
        }
    }

    private async void OnReconnectAccountClick(object sender, RoutedEventArgs e)
    {
        try
        {
            if ((sender as FrameworkElement)?.DataContext is NavItemViewModel item)
            {
                await ReconnectAccountAsync(item.AccountId);
            }
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Reconnexion du compte interrompue");
        }
    }

    private async void OnEditAccountClick(object sender, RoutedEventArgs e)
    {
        try
        {
            if ((sender as FrameworkElement)?.DataContext is NavItemViewModel item)
            {
                await EditAccountAsync(item.AccountId);
            }
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Modification du compte interrompue");
        }
    }

    private async void OnRemoveAccountClick(object sender, RoutedEventArgs e)
    {
        try
        {
            if ((sender as FrameworkElement)?.DataContext is NavItemViewModel item)
            {
                await Mailbox.RemoveAccountAsync(item.AccountId);
            }
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Retrait du compte interrompu");
        }
    }

    /// <summary>Ligne du volet dont le menu est ouvert.</summary>
    private NavItemViewModel? _navTarget;

    /// <summary>Menu d'une ligne du volet : ce qui a un sens pour elle (un dossier ordinaire, la corbeille, un compte…).</summary>
    private void OnNavMenuOpening(object? sender, object e)
    {
        if (sender is not MenuFlyout menu || menu.Target?.DataContext is not NavItemViewModel item)
        {
            return;
        }

        _navTarget = item;
        foreach (var entry in menu.Items.OfType<MenuFlyoutItem>())
        {
            switch (entry.Tag)
            {
                case "MarkAllRead":
                    entry.Visibility = UiHelpers.VisibleIf(item.CanSelect);
                    break;
                case "NewFolder":
                    entry.Text = Loc.Get(item.IsAccount ? "Nav_NewFolder" : "Nav_NewSubfolder");
                    entry.Visibility = UiHelpers.CollapsedIf(item.IsUnified);
                    break;
                case "EmptyFolder":
                    entry.Text = Loc.Get(item.Role == FolderRole.Junk ? "Nav_EmptyJunk" : "Nav_EmptyTrash");
                    entry.Visibility = UiHelpers.VisibleIf(MailboxViewModel.CanEmpty(item));
                    break;
                case "ChangeFolder":
                    entry.Visibility = UiHelpers.VisibleIf(MailboxViewModel.CanChange(item));
                    break;
                case "Reconnect":
                    entry.Visibility = UiHelpers.VisibleIfBoth(item.IsAccount, item.UsesBrowserSignIn);
                    break;
                case "Account":
                    entry.Visibility = UiHelpers.VisibleIf(item.IsAccount);
                    break;
            }
        }
    }

    private async void OnNewFolderClick(object sender, RoutedEventArgs e) => await OnNavTargetAsync(Mailbox.CreateFolderAsync, "Dossier non créé");

    private async void OnRenameFolderClick(object sender, RoutedEventArgs e) => await OnNavTargetAsync(Mailbox.RenameFolderAsync, "Dossier non renommé");

    private async void OnDeleteFolderClick(object sender, RoutedEventArgs e) => await OnNavTargetAsync(Mailbox.DeleteFolderAsync, "Dossier non supprimé");

    private async void OnMarkAllReadClick(object sender, RoutedEventArgs e) => await OnNavTargetAsync(Mailbox.MarkAllReadAsync, "Dossier non marqué lu");

    private async void OnEmptyFolderClick(object sender, RoutedEventArgs e) => await OnNavTargetAsync(Mailbox.EmptyFolderAsync, "Dossier non vidé");

    private Task OnNavTargetAsync(Func<NavItemViewModel, Task> action, string failure) =>
        _navTarget is { } item ? ActAsync(() => action(item), failure) : Task.CompletedTask;

    /// <summary>Largeur du volet de gauche (déployé ou rail d'icônes), pour le test de fumée.</summary>
    internal double NavPaneWidth => NavPane.ActualWidth;

    /// <summary>Volet de gauche déployé (dossiers) ou réduit en rail d'icônes : le style porte largeur et marges.</summary>
    private void ApplyPaneMode()
    {
        var key = Mailbox.IsPaneCompact ? "FolderRailStyle" : "FolderPaneStyle";
        if (Application.Current.Resources.TryGetValue(key, out var style) && style is Style paneStyle)
        {
            NavPane.Style = paneStyle;
        }

        ApplyPaneWidths();
    }

    // Largeurs choisies (celles affichées peuvent être plus petites dans une fenêtre étroite), et celles du début d'un glissement.
    private double _navWidth;
    private double _listWidth;
    private (double Nav, double List) _dragStart;

    /// <summary>Largeur de la liste des mails (test de fumée).</summary>
    internal double ListPaneWidth => ListPane.ActualWidth;

    /// <summary>Largeurs choisies, réduites si la fenêtre est trop étroite pour laisser sa place à la lecture.</summary>
    private void ApplyPaneWidths()
    {
        var available = RootGrid.ActualWidth;
        if (available <= 0)
        {
            return;
        }

        if (Mailbox.IsPaneCompact)
        {
            // Rail d'icônes : la largeur vient du style.
            NavPane.ClearValue(FrameworkElement.WidthProperty);
            ListPane.Width = Core.Models.PaneWidths.Fit(available - NavPane.ActualWidth + Core.Models.PaneWidths.MinNav, Core.Models.PaneWidths.MinNav, _listWidth).List;
            return;
        }

        (NavPane.Width, ListPane.Width) = Core.Models.PaneWidths.Fit(available, _navWidth, _listWidth);
    }

    /// <summary>Change les largeurs des volets et les garde dans les réglages (séparateurs, test de fumée).</summary>
    internal void ResizePanes(double nav, double list, bool save)
    {
        _navWidth = Math.Clamp(nav, Core.Models.PaneWidths.MinNav, Core.Models.PaneWidths.MaxNav);
        _listWidth = Math.Clamp(list, Core.Models.PaneWidths.MinList, Core.Models.PaneWidths.MaxList);
        ApplyPaneWidths();
        if (save)
        {
            _appSettings.Update(s =>
            {
                s.NavPaneWidth = (int)Math.Round(_navWidth);
                s.ListPaneWidth = (int)Math.Round(_listWidth);
            });
        }
    }

    private void OnSplitterStarted(object? sender, EventArgs e) =>
        _dragStart = (Mailbox.IsPaneCompact ? _navWidth : NavPane.ActualWidth, ListPane.ActualWidth);

    private void OnNavSplitterDragged(object? sender, double offset) => ResizePanes(_dragStart.Nav + offset, _listWidth, save: false);

    private void OnListSplitterDragged(object? sender, double offset) => ResizePanes(_navWidth, _dragStart.List + offset, save: false);

    private void OnSplitterCompleted(object? sender, EventArgs e) => ResizePanes(_navWidth, _listWidth, save: true);

    private void OnNavSplitterReset(object? sender, EventArgs e) => ResizePanes(Core.Models.PaneWidths.DefaultNav, _listWidth, save: true);

    private void OnListSplitterReset(object? sender, EventArgs e) => ResizePanes(_navWidth, Core.Models.PaneWidths.DefaultList, save: true);

    private void OnTogglePaneAccelerator(KeyboardAccelerator sender, KeyboardAcceleratorInvokedEventArgs args)
    {
        // Dans le texte d'un message, Ctrl+B met en gras.
        if (RootGrid.XamlRoot is { } root && FocusManager.GetFocusedElement(root) is RichEditBox)
        {
            return;
        }

        args.Handled = true;
        Mailbox.TogglePaneCommand.Execute(null);
    }

    private void OnRefreshAccelerator(KeyboardAccelerator sender, KeyboardAcceleratorInvokedEventArgs args)
    {
        args.Handled = true;
        if (Mailbox.HasAccounts && Mailbox.RefreshCommand.CanExecute(null))
        {
            Mailbox.RefreshCommand.Execute(null);
        }
    }

    /// <summary>Rail d'icônes : un clic sur un compte (ou la boîte unifiée) ouvre sa boîte de réception, même s'il est déjà en surbrillance.</summary>
    private void OnRailItemClick(object sender, ItemClickEventArgs e)
    {
        if (e.ClickedItem is NavItemViewModel item)
        {
            Mailbox.ShowInbox(item.AccountId);
        }
    }

    /// <summary>Rail d'icônes, flèches haut / bas : ouvre la boîte de réception du compte choisi (la surbrillance qui suit le dossier affiché ne fait rien).</summary>
    private void OnRailSelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (RailList.SelectedItem is NavItemViewModel item && item.AccountId != Mailbox.SelectedRailItem?.AccountId)
        {
            Mailbox.ShowInbox(item.AccountId);
        }
    }

    private void OnSearchAccelerator(KeyboardAccelerator sender, KeyboardAcceleratorInvokedEventArgs args)
    {
        args.Handled = true;
        SearchBox.Focus(FocusState.Keyboard);
    }

    private async void OnSearchSubmitted(AutoSuggestBox sender, AutoSuggestBoxQuerySubmittedEventArgs args)
    {
        try
        {
            await Messages.SearchAsync(args.QueryText);
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Recherche impossible");
        }
    }

    private void OnSearchAttachmentsChanged(bool? value) => Messages.SearchAttachments = value == true;

    private async void OnApplySearchFiltersClick(object sender, RoutedEventArgs e) => await SearchWithFiltersAsync();

    /// <summary>Entrée dans le filtre « De » : cherche, comme le bouton.</summary>
    private async void OnSearchFilterKeyDown(object sender, KeyRoutedEventArgs e)
    {
        if (e.Key == VirtualKey.Enter)
        {
            e.Handled = true;
            await SearchWithFiltersAsync();
        }
    }

    /// <summary>Recherche avec le texte et les filtres choisis (bouton « Rechercher », test de fumée).</summary>
    internal async Task SearchWithFiltersAsync()
    {
        try
        {
            SearchFiltersFlyout.Hide();
            await Messages.SearchAsync(SearchBox.Text);
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Recherche impossible");
        }
    }

    private async void OnClearSearchFiltersClick(object sender, RoutedEventArgs e)
    {
        try
        {
            SearchFiltersFlyout.Hide();
            await Messages.ClearSearchFiltersAsync();
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Filtres de recherche non effacés");
        }
    }

    /// <summary>Champ vidé : retour au dossier (ou aux seuls filtres, s'il y en a).</summary>
    private async void OnSearchTextChanged(AutoSuggestBox sender, AutoSuggestBoxTextChangedEventArgs args)
    {
        try
        {
            if (args.Reason == AutoSuggestionBoxTextChangeReason.UserInput && string.IsNullOrWhiteSpace(sender.Text) && Messages.IsSearching)
            {
                await Messages.SearchAsync(string.Empty);
            }
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Fin de recherche impossible");
        }
    }

    /// <summary>Suppr dans la liste : les mails choisis (un seul, ou toute la sélection).</summary>
    private async void OnDeleteAccelerator(KeyboardAccelerator sender, KeyboardAcceleratorInvokedEventArgs args)
    {
        if (!IsFocusInMessageList())
        {
            return;
        }

        args.Handled = true;
        await DeleteAsync(Messages.WithConversations(Messages.SelectedMessages));
    }

    /// <summary>Ctrl+Z dans la liste : la dernière suppression, ou le dernier déplacement, s'annule.</summary>
    private void OnUndoMoveAccelerator(KeyboardAccelerator sender, KeyboardAcceleratorInvokedEventArgs args)
    {
        if (IsFocusInMessageList() && Mailbox.UndoMoveCommand.CanExecute(null))
        {
            args.Handled = true;
            Mailbox.UndoMoveCommand.Execute(null);
        }
    }

    /// <summary>Ctrl+A dans la liste : tous les mails affichés sont choisis (aucun ne s'ouvre).</summary>
    private void OnSelectAllAccelerator(KeyboardAccelerator sender, KeyboardAcceleratorInvokedEventArgs args)
    {
        if (!IsFocusInMessageList())
        {
            return;
        }

        args.Handled = true;
        SelectAllMessages();
    }

    /// <summary>
    /// Le focus est-il dans la liste des mails ? Ses raccourcis (Suppr, Ctrl+A) n'agissent que là : ailleurs (recherche,
    /// message en cours d'écriture, Réglages), la touche n'est pas prise et garde son rôle habituel dans le champ.
    /// </summary>
    private bool IsFocusInMessageList()
    {
        var element = MessageList.XamlRoot is { } root ? FocusManager.GetFocusedElement(root) as DependencyObject : null;
        while (element is not null)
        {
            if (ReferenceEquals(element, MessageList))
            {
                return true;
            }

            element = VisualTreeHelper.GetParent(element);
        }

        return false;
    }

    /// <summary>Mails visés par le menu ouvert : la sélection si le mail cliqué en fait partie, sinon lui seul.</summary>
    private IReadOnlyList<MessageItemViewModel> _menuTargets = [];

    private async void OnDeleteMessageClick(object sender, RoutedEventArgs e) => await DeleteAsync(_menuTargets);

    private async void OnMarkReadClick(object sender, RoutedEventArgs e) => await SetReadAsync(_menuTargets, read: true);

    private async void OnMarkUnreadClick(object sender, RoutedEventArgs e) => await SetReadAsync(_menuTargets, read: false);

    private async void OnFlagClick(object sender, RoutedEventArgs e) => await SetFlaggedAsync(_menuTargets, flagged: true);

    private async void OnUnflagClick(object sender, RoutedEventArgs e) => await SetFlaggedAsync(_menuTargets, flagged: false);

    private async void OnArchiveClick(object sender, RoutedEventArgs e) => await ActAsync(() => Mailbox.ArchiveAsync(_menuTargets), "Archivage impossible");

    private async void OnJunkClick(object sender, RoutedEventArgs e) => await ActAsync(() => Mailbox.MarkJunkAsync(_menuTargets), "Indésirable impossible");

    private async void OnNotJunkClick(object sender, RoutedEventArgs e) => await ActAsync(() => Mailbox.NotJunkAsync(_menuTargets), "Retour en boîte de réception impossible");

    private async void OnBlockSenderClick(object sender, RoutedEventArgs e) => await ActAsync(() => Mailbox.BlockSenderAsync(_menuTargets), "Expéditeur non bloqué");

    /// <summary>Action d'un menu : les erreurs de connexion sont déjà montrées par le view-model, le reste est journalisé.</summary>
    private async Task ActAsync(Func<Task> action, string failure)
    {
        try
        {
            await action();
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "{Failure}", failure);
        }
    }

    /// <summary>Mails en train d'être glissés vers un dossier. Rien n'est donné aux autres logiciels.</summary>
    private IReadOnlyList<MessageItemViewModel> _dragged = [];

    private void OnMessagesDragStarting(object sender, DragItemsStartingEventArgs e)
    {
        _dragged = Messages.WithConversations([.. e.Items.OfType<MessageItemViewModel>()]);
        e.Cancel = _dragged.Count == 0;
        e.Data.RequestedOperation = Windows.ApplicationModel.DataTransfer.DataPackageOperation.Move;
    }

    private void OnNavDragOver(object sender, DragEventArgs e)
    {
        if ((sender as FrameworkElement)?.DataContext is NavItemViewModel item && Mailbox.CanDrop(_dragged, item))
        {
            e.AcceptedOperation = Windows.ApplicationModel.DataTransfer.DataPackageOperation.Move;
            e.DragUIOverride.Caption = Loc.Format("Messages_DropCaption", item.Title);
            e.Handled = true;
        }
    }

    private async void OnNavDrop(object sender, DragEventArgs e)
    {
        if ((sender as FrameworkElement)?.DataContext is NavItemViewModel item)
        {
            e.Handled = true;
            await DropOnFolderAsync(item, _dragged);
        }
    }

    /// <summary>Mails déposés sur un dossier (glisser-déposer, test de fumée).</summary>
    internal async Task DropOnFolderAsync(NavItemViewModel folder, IReadOnlyList<MessageItemViewModel> messages)
    {
        _dragged = [];
        if (Mailbox.CanDrop(messages, folder))
        {
            await ActAsync(() => Mailbox.MoveAsync(messages, folder), "Déplacement impossible");
        }
    }

    private void OnConversationClick(object sender, RoutedEventArgs e)
    {
        if ((sender as FrameworkElement)?.Tag is MessageItemViewModel message)
        {
            Messages.ToggleConversation(message);
        }
    }

    /// <summary>Clic sur l'étoile d'un mail : ce mail-là seulement, sans l'ouvrir.</summary>
    private async void OnStarClick(object sender, RoutedEventArgs e)
    {
        if ((sender as FrameworkElement)?.Tag is MessageItemViewModel message)
        {
            await SetFlaggedAsync([message], !message.IsFlagged);
        }
    }

    /// <summary>Pose ou retire l'étoile (étoile de la liste, clic droit sur un mail ou une sélection).</summary>
    internal async Task SetFlaggedAsync(IReadOnlyList<MessageItemViewModel> messages, bool flagged)
    {
        try
        {
            if (messages.Count > 0)
            {
                await Mailbox.SetFlaggedAsync(messages, flagged);
            }
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Étoile non changée");
        }
    }

    private void OnSelectAllClick(object sender, RoutedEventArgs e) => SelectAllMessages();

    /// <summary>Choisit tous les mails affichés (Ctrl+A, clic droit, test de fumée).</summary>
    internal void SelectAllMessages() => MessageList.SelectAll();

    /// <summary>Bouton du filtre lu / non lu affiché (test de fumée).</summary>
    internal bool IsReadFilterShown => ReadFilterButton.Visibility == Visibility.Visible;

    /// <summary>Choisit un filtre par la commande de son vrai menu : 0 = tous, 1 = non lus, 2 = lus, 3 = avec étoile (test de fumée).</summary>
    internal void ChooseReadFilter(int index)
    {
        var item = (MenuFlyoutItem)((MenuFlyout)ReadFilterButton.Flyout).Items[index];
        item.Command.Execute(item.CommandParameter);
    }

    /// <summary>Choisit des mails voisins, comme Maj + clic (test de fumée).</summary>
    internal void SelectMessageRange(int first, int count)
    {
        MessageList.SelectedItems.Clear();
        MessageList.SelectRange(new Microsoft.UI.Xaml.Data.ItemIndexRange(first, (uint)count));
    }

    /// <summary>Supprimer : corbeille, ou définitif après confirmation (voir MailboxViewModel.DeleteAsync).</summary>
    internal async Task DeleteAsync(IReadOnlyList<MessageItemViewModel> messages)
    {
        try
        {
            if (messages.Count > 0)
            {
                await Mailbox.DeleteAsync(messages);
            }
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Suppression impossible");
        }
    }

    /// <summary>Marquer lus ou non lus (clic droit sur un mail ou une sélection).</summary>
    internal async Task SetReadAsync(IReadOnlyList<MessageItemViewModel> messages, bool read)
    {
        try
        {
            if (messages.Count > 0)
            {
                await Mailbox.SetReadAsync(messages, read);
            }
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Lu / non lu impossible");
        }
    }

    /// <summary>
    /// Menu d'un mail : il vise toute la sélection si ce mail en fait partie, sinon lui seul. Les textes donnent le
    /// nombre de mails, « lu » et « non lu » n'apparaissent que s'ils changent quelque chose, « Déplacer vers » liste
    /// les dossiers du compte (aucun si la sélection mêle plusieurs comptes).
    /// </summary>
    private void OnMessageMenuOpening(object? sender, object e)
    {
        if (sender is not MenuFlyout menu || menu.Target?.DataContext is not MessageItemViewModel message)
        {
            return;
        }

        var targets = _menuTargets = Messages.TargetsOf(message);
        var count = targets.Count;
        foreach (var entry in menu.Items)
        {
            switch (entry)
            {
                case MenuFlyoutItem { Tag: "MarkRead" } markRead:
                    markRead.Text = count > 1 ? Loc.Format("Messages_MarkReadMany", count) : Loc.Get("Messages_MarkRead");
                    markRead.Visibility = UiHelpers.VisibleIf(targets.Any(m => !m.IsRead));
                    break;
                case MenuFlyoutItem { Tag: "MarkUnread" } markUnread:
                    markUnread.Text = count > 1 ? Loc.Format("Messages_MarkUnreadMany", count) : Loc.Get("Messages_MarkUnread");
                    markUnread.Visibility = UiHelpers.VisibleIf(targets.Any(m => m.IsRead));
                    break;
                case MenuFlyoutItem { Tag: "Flag" } flag:
                    flag.Text = count > 1 ? Loc.Format("Messages_FlagMany", count) : Loc.Get("Reader_Flag");
                    flag.Visibility = UiHelpers.VisibleIf(targets.Any(m => !m.IsFlagged));
                    break;
                case MenuFlyoutItem { Tag: "Unflag" } unflag:
                    unflag.Text = count > 1 ? Loc.Format("Messages_UnflagMany", count) : Loc.Get("Reader_Unflag");
                    unflag.Visibility = UiHelpers.VisibleIf(targets.Any(m => m.IsFlagged));
                    break;
                case MenuFlyoutItem { Tag: "Archive" } archive:
                    archive.Text = count > 1 ? Loc.Format("Messages_ArchiveMany", count) : Loc.Get("Messages_Archive");
                    break;
                case MenuFlyoutItem { Tag: "Junk" } junk:
                    junk.Text = count > 1 ? Loc.Format("Messages_JunkMany", count) : Loc.Get("Messages_Junk");
                    junk.Visibility = UiHelpers.VisibleIf(targets.Any(m => !Mailbox.IsJunk(m)));
                    break;
                case MenuFlyoutItem { Tag: "NotJunk" } notJunk:
                    notJunk.Text = count > 1 ? Loc.Format("Messages_NotJunkMany", count) : Loc.Get("Messages_NotJunk");
                    notJunk.Visibility = UiHelpers.VisibleIf(targets.All(m => Mailbox.IsJunk(m)));
                    break;
                case MenuFlyoutItem { Tag: "Block" } block:
                    block.Visibility = UiHelpers.VisibleIf(Mailbox.CanBlock(targets));
                    break;
                case MenuFlyoutItem { Tag: "Delete" } delete:
                    delete.Text = count > 1 ? Loc.Format("Messages_DeleteMany", count) : Loc.Get("Messages_Delete");
                    break;
                case MenuFlyoutSubItem { Tag: "Always" } always:
                    always.Visibility = UiHelpers.VisibleIf(Mailbox.CanAlwaysMove(targets));
                    FillMoveTargets(always, targets, Mailbox.AlwaysMoveAsync);
                    break;
                case MenuFlyoutSubItem moveTo:
                    moveTo.Text = count > 1 ? Loc.Format("Messages_MoveToMany", count) : Loc.Get("Messages_MoveTo");
                    FillMoveTargets(moveTo, targets, Mailbox.MoveAsync);
                    break;
            }
        }
    }

    private void FillMoveTargets(MenuFlyoutSubItem moveTo, IReadOnlyList<MessageItemViewModel> messages, Func<IReadOnlyList<MessageItemViewModel>, NavItemViewModel, Task> action)
    {
        moveTo.Items.Clear();
        foreach (var target in Mailbox.MoveTargets(messages))
        {
            var item = new MenuFlyoutItem { Text = target.Title };
            item.Click += async (_, _) =>
            {
                try
                {
                    await action(messages, target);
                }
                catch (Exception ex)
                {
                    _logger.LogError(ex, "Déplacement impossible");
                }
            };
            moveTo.Items.Add(item);
        }

        moveTo.IsEnabled = moveTo.Items.Count > 0;
    }

    /// <summary>
    /// Dossier choisi (clic, flèches haut / bas) : affiché. La ligne d'un compte ne choisit rien (son clic le replie ou
    /// le déplie, voir <see cref="OnNavTapped"/>), et un dossier qui quitte le volet (compte replié) reste affiché : la
    /// surbrillance revient sur le dossier affiché, ou disparaît s'il est masqué.
    /// </summary>
    private void OnNavSelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (NavList.SelectedItem is NavItemViewModel { IsAccount: false } item)
        {
            Mailbox.SelectedItem = item;
        }
        else
        {
            DispatcherQueue.TryEnqueue(SyncNavSelection);
        }
    }

    /// <summary>Surbrillance du volet = dossier affiché s'il est visible (compte déplié), sinon aucune.</summary>
    private void SyncNavSelection()
    {
        var shown = Mailbox.SelectedItem is { } item && Mailbox.Items.Contains(item) ? item : null;
        if (!ReferenceEquals(NavList.SelectedItem, shown))
        {
            NavList.SelectedItem = shown;
        }
    }

    private void OnNavTapped(object sender, TappedRoutedEventArgs e)
    {
        if (NavItemFrom(e.OriginalSource) is { IsAccount: true } account)
        {
            DispatcherQueue.TryEnqueue(() => SetAccountExpanded(account.AccountId, !account.IsExpanded));
        }
    }

    /// <summary>
    /// Clavier sur la ligne d'un compte : Entrée ou Espace replient ou déplient, flèche gauche replie, flèche droite
    /// déplie ; flèche gauche sur un dossier remonte à la ligne de son compte (comme l'Explorateur).
    /// </summary>
    private void OnNavPreviewKeyDown(object sender, KeyRoutedEventArgs e)
    {
        if (NavItemFrom(e.OriginalSource) is not { IsUnified: false } item)
        {
            return;
        }

        switch (e.Key)
        {
            case VirtualKey.Enter or VirtualKey.Space when item.IsAccount:
                SetAccountExpanded(item.AccountId, !item.IsExpanded);
                break;
            case VirtualKey.Left when item.IsAccount && item.IsExpanded:
                SetAccountExpanded(item.AccountId, false);
                break;
            case VirtualKey.Right when item.IsAccount && !item.IsExpanded:
                SetAccountExpanded(item.AccountId, true);
                break;
            case VirtualKey.Left when !item.IsAccount
                && Mailbox.Items.FirstOrDefault(i => i.IsAccount && i.AccountId == item.AccountId) is { } account
                && NavList.ContainerFromItem(account) is ListViewItem container:
                container.Focus(FocusState.Keyboard);
                break;
            default:
                return;
        }

        e.Handled = true;
    }

    /// <summary>Replie ou déplie un compte du volet de gauche (clic, clavier, test de fumée).</summary>
    internal void SetAccountExpanded(string accountId, bool expanded)
    {
        try
        {
            Mailbox.SetExpanded(accountId, expanded);
            SyncNavSelection();
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Compte non replié / déplié");
        }
    }

    /// <summary>Ligne du volet sous un élément (clic, touche) : remonte jusqu'à son conteneur de la liste.</summary>
    private NavItemViewModel? NavItemFrom(object? source)
    {
        var element = source as DependencyObject;
        while (element is not null and not ListViewItem && !ReferenceEquals(element, NavList))
        {
            element = VisualTreeHelper.GetParent(element);
        }

        return element is ListViewItem container ? NavList.ItemFromContainer(container) as NavItemViewModel : null;
    }

    /// <summary>Clic sur un brouillon gardé : il revient dans la rédaction (le message ouvert est d'abord proposé à « Garder »).</summary>
    private async void OnKeptDraftClick(object sender, ItemClickEventArgs e)
    {
        try
        {
            if (e.ClickedItem is DraftItem item)
            {
                DraftsFlyout.Hide();
                await Drafts.ResumeAsync(item);
            }
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Brouillon non repris");
        }
    }

    private async void OnDeleteKeptDraftClick(object sender, RoutedEventArgs e)
    {
        try
        {
            if ((sender as FrameworkElement)?.Tag is DraftItem item)
            {
                DraftsFlyout.Hide();
                await Drafts.DeleteAsync(item);
            }
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Brouillon non supprimé");
        }
    }

    private async void OnSendQueuedClick(object sender, RoutedEventArgs e)
    {
        try
        {
            if ((sender as FrameworkElement)?.Tag is OutboxItem item)
            {
                OutboxFlyout.Hide();
                await Outbox.SendNowAsync(item);
            }
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Message de la boîte d'envoi non envoyé");
        }
    }

    private async void OnEditQueuedClick(object sender, RoutedEventArgs e)
    {
        try
        {
            if ((sender as FrameworkElement)?.Tag is OutboxItem item)
            {
                OutboxFlyout.Hide();
                await Outbox.EditAsync(item);
            }
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Message de la boîte d'envoi non repris");
        }
    }

    /// <summary>Double-clic sur un mail : dans sa propre fenêtre ; sur un brouillon : reprendre l'écriture.</summary>
    private async void OnMessageDoubleTapped(object sender, DoubleTappedRoutedEventArgs e)
    {
        try
        {
            if ((e.OriginalSource as FrameworkElement)?.DataContext is not MessageItemViewModel message || IsInButton(e.OriginalSource))
            {
                return;
            }

            e.Handled = true;
            if (!Mailbox.IsDraft(message))
            {
                await OpenInWindowAsync(message);
            }
            else if (_services.GetRequiredService<AccountStore>().Find(message.AccountId) is { } account)
            {
                await Composer.ResumeFromServerAsync(account, message.Folder, message.Uid);
            }
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Mail non ouvert");
        }
    }

    private void OnMessageTapped(object sender, TappedRoutedEventArgs e)
    {
        if ((e.OriginalSource as FrameworkElement)?.DataContext is MessageItemViewModel message && !IsInButton(e.OriginalSource))
        {
            Mailbox.OnMessageTapped(message);
        }
    }

    /// <summary>Le clic vise un bouton de la ligne (l'étoile), pas le mail.</summary>
    private bool IsInButton(object? source)
    {
        var element = source as DependencyObject;
        while (element is not null and not ListViewItem && !ReferenceEquals(element, MessageList))
        {
            if (element is Button)
            {
                return true;
            }

            element = VisualTreeHelper.GetParent(element);
        }

        return false;
    }

    /// <summary>
    /// Sélection changée : un seul mail choisi s'ouvre dans le volet de lecture (voir MailboxViewModel) ; plusieurs
    /// (Ctrl+A, Maj / Ctrl + clic) ne changent pas le mail ouvert.
    /// </summary>
    private void OnMessageSelectionChanged(object sender, SelectionChangedEventArgs e) =>
        Messages.SetSelection(MessageList.SelectedItems.OfType<MessageItemViewModel>());

    private void ResizeForDpi(int width, int height)
    {
        var hwnd = WinRT.Interop.WindowNative.GetWindowHandle(this);
        var scale = NativeMethods.GetDpiForWindow(hwnd) / 96.0;
        if (scale <= 0)
        {
            scale = 1;
        }

        AppWindow.Resize(new SizeInt32((int)(width * scale), (int)(height * scale)));
    }
}
