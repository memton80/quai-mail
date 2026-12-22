using System.Collections.Concurrent;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using Microsoft.Web.WebView2.Core;
using QuaiMail.App.Localization;
using QuaiMail.Core.Reading;
using QuaiMail.Core.Storage;
using QuaiMail.Core.ViewModels;
using Windows.Graphics.Imaging;
using Windows.Storage.Streams;
using Windows.System;

namespace QuaiMail.App.Views;

/// <summary>
/// Volet de lecture. Le corps du mail est affiché par une WebView2 <b>verrouillée</b> (CLAUDE.md) : JavaScript coupé,
/// pas de messages web, ni menus, ni outils de développement, ni raccourcis du navigateur, ni zoom par pincement, ni
/// remplissage automatique, ni téléchargement, ni permission ; toute navigation est annulée (un lien cliqué passe par
/// une confirmation, puis le navigateur par défaut) ; seules les adresses locales sont servies (page, images jointes,
/// feuille de style), le reste est refusé, sauf les images distantes d'un mail pour lequel l'utilisateur les a demandées.
/// Données dans <c>%LOCALAPPDATA%\QuaiMail\webview</c>, vidées au démarrage et à la fermeture.
/// </summary>
public sealed partial class ReaderView : UserControl
{
    /// <summary>Hôte virtuel du dossier <c>Assets/Mail</c> (feuille de style du gabarit).</summary>
    public const string ReaderHost = "reader.quaimail.example";

    private readonly ConcurrentQueue<string> _refused = new();
    private readonly ILogger _logger;
    private readonly string _dataFolder;
    private string? _expectedPage;
    private bool _initializing;

    /// <summary>Volet de lecture de la fenêtre principale.</summary>
    public ReaderView()
        : this(App.Current.Services.GetRequiredService<ReaderViewModel>(), isDetached: false)
    {
    }

    /// <param name="isDetached">Lecture dans une fenêtre à part.</param>
    internal ReaderView(ReaderViewModel reader, bool isDetached)
    {
        var services = App.Current.Services;
        Reader = reader;
        IsDetached = isDetached;
        _logger = services.GetRequiredService<ILogger<ReaderView>>();
        _dataFolder = services.GetRequiredService<AppPaths>().WebViewDirectory;
        InitializeComponent();
        RuntimeMissing.IsOpen = false;
        Reader.PageChanged += (_, _) => DispatcherQueue.TryEnqueue(ShowPage);
        ActualThemeChanged += (_, _) => ApplyTheme();
        Loaded += async (_, _) => await InitializeAsync();
        AddShortcuts();
    }

    /// <summary>
    /// Raccourcis du mail affiché. Ils restent actifs sous la rédaction et sous une boîte de dialogue, où ils ne doivent rien
    /// faire. Le « + » et le « - » du clavier principal n'ont pas de nom dans <see cref="VirtualKey"/> ; sur un clavier
    /// français, « - » est sur la touche 6.
    /// </summary>
    private void AddShortcuts()
    {
        KeyboardAcceleratorPlacementMode = KeyboardAcceleratorPlacementMode.Hidden;
        const VirtualKey plus = (VirtualKey)187;
        const VirtualKey minus = (VirtualKey)189;
        Add(VirtualKeyModifiers.Control, Print, VirtualKey.P);
        Add(VirtualKeyModifiers.None, FindNext, VirtualKey.F3);
        Add(VirtualKeyModifiers.Shift, FindPrevious, VirtualKey.F3);
        Add(VirtualKeyModifiers.Control, Reader.LargerText, plus, VirtualKey.Add);
        Add(VirtualKeyModifiers.Control, Reader.SmallerText, minus, VirtualKey.Subtract, VirtualKey.Number6);
        Add(VirtualKeyModifiers.Control, Reader.ResetTextSize, VirtualKey.Number0, VirtualKey.NumberPad0);

        void Add(VirtualKeyModifiers modifiers, Action action, params VirtualKey[] keys)
        {
            foreach (var key in keys)
            {
                var accelerator = new KeyboardAccelerator { Key = key, Modifiers = modifiers };
                accelerator.Invoked += (_, args) =>
                {
                    if (CanAct)
                    {
                        args.Handled = true;
                        action();
                    }
                };
                KeyboardAccelerators.Add(accelerator);
            }
        }
    }

    /// <summary>Un mail est affiché, visible, et aucune question n'est posée.</summary>
    private bool CanAct => Reader.Content is not null && !Reader.IsCovered && App.Current.Services.GetRequiredService<Services.DialogService>().Current is null;

    private CoreWebView2Find? _find;

    /// <summary>Mots trouvés dans le mail affiché (test de fumée).</summary>
    internal int FindMatches { get; private set; }

    private void OnFindClick(object sender, RoutedEventArgs e) => OpenFind();

    private void OnFindNextClick(object sender, RoutedEventArgs e) => FindNext();

    private void OnFindPreviousClick(object sender, RoutedEventArgs e) => FindPrevious();

    private void OnFindCloseClick(object sender, RoutedEventArgs e) => CloseFind();

    private async void OnFindTextChanged(object sender, TextChangedEventArgs e) => await FindAsync(FindBox.Text);

    private void OnFindKeyDown(object sender, KeyRoutedEventArgs e)
    {
        switch (e.Key)
        {
            case VirtualKey.Enter:
                FindNext();
                break;
            case VirtualKey.Escape:
                CloseFind();
                break;
            default:
                return;
        }

        e.Handled = true;
    }

    /// <summary>« Rechercher dans ce mail » : la barre s'ouvre, prête à taper.</summary>
    internal void OpenFind()
    {
        FindBar.Visibility = Visibility.Visible;
        FindBox.Focus(FocusState.Programmatic);
        FindBox.SelectAll();
    }

    /// <summary>F3 : ouvre la recherche, ou passe au mot suivant.</summary>
    private void FindNext()
    {
        if (FindBar.Visibility == Visibility.Collapsed)
        {
            OpenFind();
        }
        else if (FindMatches > 0)
        {
            Find(find => find.FindNext());
        }
    }

    private void FindPrevious()
    {
        if (FindBar.Visibility == Visibility.Visible && FindMatches > 0)
        {
            Find(find => find.FindPrevious());
        }
    }

    internal void CloseFind()
    {
        if (FindBar.Visibility == Visibility.Visible)
        {
            FindBar.Visibility = Visibility.Collapsed;
            FindBox.Text = string.Empty;
            StopFind();
        }
    }

    private void StopFind()
    {
        Find(find => find.Stop());
        FindMatches = 0;
        FindCount.Text = string.Empty;
    }

    private void Find(Action<CoreWebView2Find> action)
    {
        try
        {
            if (_find is { } find)
            {
                action(find);
            }
        }
        catch (Exception ex)
        {
            _logger.LogWarning("Recherche dans le mail interrompue ({Error})", ex.GetType().Name);
        }
    }

    /// <summary>Surligne un texte dans le mail affiché (recherche de la WebView2 : aucun script, rien ne change dans la page).</summary>
    internal async Task FindAsync(string text)
    {
        if (Body.CoreWebView2 is not { } core)
        {
            return;
        }

        if (string.IsNullOrWhiteSpace(text))
        {
            StopFind();
            return;
        }

        try
        {
            if (_find is null)
            {
                _find = core.Find;
                _find.MatchCountChanged += (_, _) => ShowFindCount();
                _find.ActiveMatchIndexChanged += (_, _) => ShowFindCount();
            }

            var options = core.Environment.CreateFindOptions();
            options.FindTerm = text;
            options.ShouldHighlightAllMatches = true;
            options.SuppressDefaultFindDialog = true;
            await _find.StartAsync(options);
            ShowFindCount();
        }
        catch (Exception ex)
        {
            // Runtime WebView2 trop ancien pour cette recherche (il se met à jour tout seul avec Edge).
            _logger.LogWarning("Recherche dans le mail indisponible ({Error})", ex.GetType().Name);
            _find = null;
            FindMatches = 0;
            FindCount.Text = Loc.Get("Reader_FindUnavailable");
        }
    }

    private void ShowFindCount() => Find(find =>
    {
        FindMatches = find.MatchCount;
        FindCount.Text = FindMatches > 0 ? Loc.Format("Reader_FindCount", Math.Max(1, find.ActiveMatchIndex), FindMatches) : Loc.Get("Reader_FindNone");
    });

    private void OnPrintClick(object sender, RoutedEventArgs e) => Print();

    /// <summary>Imprime le mail affiché, par la boîte de dialogue d'impression de Windows.</summary>
    private void Print()
    {
        try
        {
            if (Reader.Content is not null)
            {
                Body.CoreWebView2?.ShowPrintUI(CoreWebView2PrintDialogKind.System);
            }
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Impression impossible");
        }
    }

    /// <summary>Test de fumée : la même impression, dans un fichier PDF.</summary>
    internal async Task<bool> PrintToPdfAsync(string path) => Body.CoreWebView2 is { } core && await core.PrintToPdfAsync(path, null);

    /// <summary>Test de fumée : clarté moyenne du mail affiché, de 0 (noir) à 255 (blanc).</summary>
    internal async Task<double> BrightnessAsync()
    {
        using var image = new InMemoryRandomAccessStream();
        await Body.CoreWebView2!.CapturePreviewAsync(CoreWebView2CapturePreviewImageFormat.Png, image);
        image.Seek(0);
        var pixels = (await (await BitmapDecoder.CreateAsync(image)).GetPixelDataAsync()).DetachPixelData();
        return pixels.Where((_, i) => i % 4 != 3).Average(value => (double)value);
    }

    public ReaderViewModel Reader { get; }

    /// <summary>Lecture dans une fenêtre à part, et non dans le volet de la fenêtre principale.</summary>
    internal bool IsDetached { get; }

    /// <summary>Réponse ou transfert ouvert : la rédaction est dans la fenêtre principale, qui doit revenir devant.</summary>
    internal event EventHandler? ComposerOpened;

    /// <summary>« Ouvrir dans une fenêtre ».</summary>
    internal event EventHandler? WindowRequested;

    private void OnOpenWindowClick(object sender, RoutedEventArgs e) => WindowRequested?.Invoke(this, EventArgs.Empty);

    /// <summary>
    /// Le moteur WebView2, partagé par le volet de lecture et les fenêtres de mail : un seul dossier de données, vidé avant sa
    /// création et à la fermeture de Quai Mail.
    /// </summary>
    private static Task<CoreWebView2Environment>? _shared;

    private Task<CoreWebView2Environment> SharedEnvironmentAsync()
    {
        if (_shared is null or { IsFaulted: true } or { IsCanceled: true })
        {
            ClearDataFolder();
            var options = new CoreWebView2EnvironmentOptions
            {
                AllowSingleSignOnUsingOSPrimaryAccount = false,
                AreBrowserExtensionsEnabled = false,
                IsCustomCrashReportingEnabled = true,
            };
            _shared = CoreWebView2Environment.CreateWithOptionsAsync(string.Empty, _dataFolder, options).AsTask();
        }

        return _shared;
    }

    /// <summary>WebView2 prête (moteur trouvé, réglages verrouillés).</summary>
    public bool IsReady => Body.CoreWebView2 is not null && !_initializing;

    /// <summary>Test de fumée : les images distantes autorisées sont tout de même refusées (aucun réseau), mais notées.</summary>
    public bool OfflineImages { get; set; }

    /// <summary>Dernière page chargée avec succès (adresse locale).</summary>
    public string? LoadedPage { get; private set; }

    /// <summary>Navigations annulées (liens, redirections, cadres, nouvelles fenêtres).</summary>
    public int CancelledNavigations { get; private set; }

    /// <summary>Adresses servies par l'hôte local (page, images jointes).</summary>
    public int ServedRequests { get; private set; }

    /// <summary>Images distantes laissées passer (mail pour lequel l'utilisateur a demandé les images).</summary>
    public int AllowedRemoteImages { get; private set; }

    /// <summary>Requêtes refusées (hors de l'hôte local) : leur adresse, pour le test de fumée.</summary>
    public IReadOnlyCollection<string> RefusedRequests => _refused;

    public CoreWebView2Settings? Settings => Body.CoreWebView2?.Settings;

    /// <summary>Fermeture : la WebView2 s'arrête et ses données (cookies, cache) sont effacées.</summary>
    public void Shutdown()
    {
        try
        {
            Body.Close();
        }
        catch (Exception)
        {
            // Déjà fermée.
        }

        if (!IsDetached)
        {
            ClearDataFolder();
        }
    }

    /// <summary>Test de fumée : demande une navigation vers une adresse quelconque (elle doit être annulée).</summary>
    internal void TryNavigate(string uri) => Body.CoreWebView2?.Navigate(uri);

    private async Task InitializeAsync()
    {
        if (Body.CoreWebView2 is not null || _initializing)
        {
            return;
        }

        _initializing = true;
        try
        {
            try
            {
                _ = CoreWebView2Environment.GetAvailableBrowserVersionString();
            }
            catch (Exception ex)
            {
                // Runtime WebView2 absent : message clair et lien officiel, rien n'est téléchargé en douce.
                _logger.LogWarning("Runtime WebView2 introuvable ({Error})", ex.GetType().Name);
                RuntimeMissing.IsOpen = true;
                return;
            }

            var environment = await SharedEnvironmentAsync();
            await Body.EnsureCoreWebView2Async(environment);
            Lock(Body.CoreWebView2!, environment);
            _logger.LogInformation("Lecture : WebView2 {Version} prête, verrouillée", environment.BrowserVersionString);
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "WebView2 de lecture impossible à préparer");
            RuntimeMissing.IsOpen = true;
        }
        finally
        {
            _initializing = false;
        }

        ShowPage();
    }

    private void Lock(CoreWebView2 core, CoreWebView2Environment environment)
    {
        var settings = core.Settings;
        settings.IsScriptEnabled = false;
        settings.IsWebMessageEnabled = false;
        settings.AreDefaultScriptDialogsEnabled = false;
        settings.AreDefaultContextMenusEnabled = false;
        settings.AreDevToolsEnabled = false;
        settings.AreHostObjectsAllowed = false;
        settings.AreBrowserAcceleratorKeysEnabled = false;
        settings.IsPinchZoomEnabled = false;
        settings.IsSwipeNavigationEnabled = false;
        settings.IsGeneralAutofillEnabled = false;
        settings.IsPasswordAutosaveEnabled = false;
        settings.IsStatusBarEnabled = false;
        settings.IsBuiltInErrorPageEnabled = false;
        settings.IsReputationCheckingRequired = false;

        core.Profile.PreferredTrackingPreventionLevel = CoreWebView2TrackingPreventionLevel.Strict;
        ApplyTheme();

        // Feuille de style du gabarit (Assets/Mail), servie par un nom d'hôte virtuel. La page vient d'une autre origine :
        // « Deny » refuserait aussi la feuille de style ; « DenyCors » ne laisse passer que ce genre de ressource.
        core.SetVirtualHostNameToFolderMapping(ReaderHost, Path.Combine(AppContext.BaseDirectory, "Assets", "Mail"), CoreWebView2HostResourceAccessKind.DenyCors);

        // Toutes les requêtes passent par ici : la page et les images jointes sont servies depuis la mémoire, le reste
        // est refusé (seconde barrière après la politique CSP du gabarit).
        core.AddWebResourceRequestedFilter("*", CoreWebView2WebResourceContext.All);
        core.WebResourceRequested += (_, args) => OnResourceRequested(environment, args);

        core.NavigationStarting += (_, args) =>
        {
            if (args.Uri == _expectedPage)
            {
                return;
            }

            args.Cancel = true;
            CancelledNavigations++;
            if (args.IsUserInitiated)
            {
                OpenLink(args.Uri);
            }
        };
        core.FrameNavigationStarting += (_, args) =>
        {
            args.Cancel = true;
            CancelledNavigations++;
        };
        core.NewWindowRequested += (_, args) =>
        {
            args.Handled = true;
            CancelledNavigations++;
            if (args.IsUserInitiated)
            {
                OpenLink(args.Uri);
            }
        };
        core.LaunchingExternalUriScheme += (_, args) =>
        {
            args.Cancel = true;
            CancelledNavigations++;
            if (args.IsUserInitiated)
            {
                OpenLink(args.Uri);
            }
        };
        core.DownloadStarting += (_, args) =>
        {
            args.Cancel = true;
            args.Handled = true;
        };
        core.PermissionRequested += (_, args) => args.State = CoreWebView2PermissionState.Deny;
        core.ContextMenuRequested += (_, args) => args.Handled = true;
        core.NavigationCompleted += (_, args) =>
        {
            if (args.IsSuccess && core.Source == _expectedPage)
            {
                LoadedPage = _expectedPage;
            }
        };
        core.ProcessFailed += (_, args) => _logger.LogWarning("WebView2 de lecture : processus arrêté ({Kind})", args.ProcessFailedKind);
    }

    private void OnResourceRequested(CoreWebView2Environment environment, CoreWebView2WebResourceRequestedEventArgs args)
    {
        if (!Uri.TryCreate(args.Request.Uri, UriKind.Absolute, out var uri))
        {
            args.Response = environment.CreateWebResourceResponse(null, 400, "Bad Request", string.Empty);
            return;
        }

        if (uri.Host == ReaderHost && uri.Scheme == "https" && args.Request.Method == "GET")
        {
            // Dossier Assets/Mail (hôte virtuel) : rien à faire ici.
            return;
        }

        if (uri.Host == HtmlCleaner.MessageHost && uri.Scheme == "https")
        {
            ServeLocal(environment, args, uri);
            return;
        }

        if (Reader.RemoteImagesShown && args.ResourceContext == CoreWebView2WebResourceContext.Image && uri.Scheme is "http" or "https")
        {
            AllowedRemoteImages++;
            if (!OfflineImages)
            {
                // Image distante d'un mail pour lequel l'utilisateur les a demandées.
                return;
            }
        }

        _refused.Enqueue(uri.Host);
        args.Response = environment.CreateWebResourceResponse(null, 403, "Forbidden", string.Empty);
    }

    private void ServeLocal(CoreWebView2Environment environment, CoreWebView2WebResourceRequestedEventArgs args, Uri uri)
    {
        var path = uri.AbsolutePath;
        if (path.StartsWith("/page/", StringComparison.Ordinal) && uri.AbsoluteUri == _expectedPage && Reader.Page is { Length: > 0 } page)
        {
            ServedRequests++;
            args.Response = Respond(environment, System.Text.Encoding.UTF8.GetBytes(page), "text/html; charset=utf-8", page: true);
            return;
        }

        if (path.StartsWith("/cid/", StringComparison.Ordinal) && Reader.Content is { } content)
        {
            var deferral = args.GetDeferral();
            _ = Task.Run(async () =>
            {
                try
                {
                    var id = Uri.UnescapeDataString(path["/cid/".Length..]);
                    var image = await content.GetImageAsync(id);
                    DispatcherQueue.TryEnqueue(() =>
                    {
                        try
                        {
                            if (image is { } found && found.ContentType.StartsWith("image/", StringComparison.OrdinalIgnoreCase)
                                && !found.ContentType.Contains("svg", StringComparison.OrdinalIgnoreCase))
                            {
                                ServedRequests++;
                                args.Response = Respond(environment, found.Data, found.ContentType, page: false);
                            }
                            else
                            {
                                args.Response = environment.CreateWebResourceResponse(null, 404, "Not Found", string.Empty);
                            }
                        }
                        finally
                        {
                            deferral.Complete();
                        }
                    });
                }
                catch (Exception)
                {
                    DispatcherQueue.TryEnqueue(() => deferral.Complete());
                }
            });
            return;
        }

        args.Response = environment.CreateWebResourceResponse(null, 404, "Not Found", string.Empty);
    }

    private static CoreWebView2WebResourceResponse Respond(CoreWebView2Environment environment, byte[] content, string contentType, bool page)
    {
        var headers = $"Content-Type: {contentType}\r\nX-Content-Type-Options: nosniff\r\nReferrer-Policy: no-referrer\r\nCache-Control: no-store";
        if (page)
        {
            // Barrière en plus de la politique du gabarit (les deux s'appliquent) : ni script, ni cadre, ni formulaire.
            headers += "\r\nContent-Security-Policy: script-src 'none'; object-src 'none'; frame-src 'none'; form-action 'none'; base-uri 'none'";
        }

        return environment.CreateWebResourceResponse(new MemoryStream(content).AsRandomAccessStream(), 200, "OK", headers);
    }

    private void ShowPage()
    {
        if (Body.CoreWebView2 is not { } core)
        {
            return;
        }

        LoadedPage = null;
        CloseFind();
        if (string.IsNullOrEmpty(Reader.Page))
        {
            // Aucun mail : la WebView2 est masquée (l'ancien mail ne reste pas visible derrière l'état vide).
            _expectedPage = null;
            Body.Visibility = Visibility.Collapsed;
            return;
        }

        Body.Visibility = Visibility.Visible;
        _expectedPage = $"{HtmlCleaner.MessageOrigin}/page/{Reader.PageNumber}";
        core.Navigate(_expectedPage);
    }

    private async void OpenLink(string address)
    {
        try
        {
            if (Uri.TryCreate(address, UriKind.Absolute, out var uri))
            {
                await Reader.OpenLinkAsync(uri);
            }
        }
        catch (Exception ex)
        {
            _logger.LogWarning("Lien non ouvert ({Error})", ex.GetType().Name);
        }
    }

    private void ApplyTheme()
    {
        if (Body.CoreWebView2 is { } core)
        {
            core.Profile.PreferredColorScheme = ActualTheme == ElementTheme.Dark ? CoreWebView2PreferredColorScheme.Dark : CoreWebView2PreferredColorScheme.Light;
        }
    }

    private void ClearDataFolder()
    {
        if (!Directory.Exists(_dataFolder))
        {
            return;
        }

        try
        {
            Directory.Delete(_dataFolder, recursive: true);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // Encore utilisé par un processus de la WebView2 : effacé au prochain démarrage.
        }
    }

    private void OnDeleteClick(object sender, RoutedEventArgs e) => Act((mailbox, message) => mailbox.DeleteAsync(message));

    private void OnBlockSenderClick(object sender, RoutedEventArgs e) => Act((mailbox, message) => mailbox.BlockSenderAsync([message]));

    private void OnArchiveClick(object sender, RoutedEventArgs e) => Act((mailbox, message) => mailbox.ArchiveAsync([message]));

    private void OnJunkClick(object sender, RoutedEventArgs e) =>
        Act((mailbox, message) => mailbox.IsJunk(message) ? mailbox.NotJunkAsync([message]) : mailbox.MarkJunkAsync([message]));

    /// <summary>Action sur le mail affiché (supprimer, archiver, indésirable).</summary>
    private async void Act(Func<MailboxViewModel, MessageItemViewModel, Task> action)
    {
        try
        {
            var mailbox = App.Current.Services.GetRequiredService<MailboxViewModel>();
            if (mailbox.RowOf(Reader) is { } message)
            {
                await action(mailbox, message);
            }
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Action impossible sur le mail affiché");
        }
    }

    private async void OnResumeDraftClick(object sender, RoutedEventArgs e)
    {
        try
        {
            if (Reader is { Account: { } account, Folder: { } folder, Uid: { } uid })
            {
                await App.Current.Services.GetRequiredService<ComposerViewModel>().ResumeFromServerAsync(account, folder, uid);
            }
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Brouillon du serveur non repris");
        }
    }

    private void OnReplyClick(object sender, RoutedEventArgs e) => Respond(c => c.ReplyAsync(Reader.Content!, Reader.Account!, all: false, Reader.Folder));

    private void OnReplyAllClick(object sender, RoutedEventArgs e) => Respond(c => c.ReplyAsync(Reader.Content!, Reader.Account!, all: true, Reader.Folder));

    private void OnForwardClick(object sender, RoutedEventArgs e) => Respond(c => c.ForwardAsync(Reader.Content!, Reader.Account!, Reader.Folder));

    /// <summary>
    /// Bouton, ou son raccourci clavier : celui-ci reste actif sous la rédaction et sous une boîte de dialogue, où il ne doit
    /// rien faire.
    /// </summary>
    private async void Respond(Func<ComposerViewModel, Task<bool>> action)
    {
        try
        {
            if (CanAct && Reader.Account is not null)
            {
                if (await action(App.Current.Services.GetRequiredService<ComposerViewModel>()))
                {
                    ComposerOpened?.Invoke(this, EventArgs.Empty);
                }
            }
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Réponse impossible à préparer");
        }
    }

    private async void OnAttachmentClick(object sender, RoutedEventArgs e)
    {
        try
        {
            // L'élément est dans Tag : ItemsRepeater ne remplit pas DataContext quand le modèle utilise x:Bind.
            if ((sender as FrameworkElement)?.Tag is AttachmentInfo attachment)
            {
                await Reader.SaveAttachmentAsync(attachment);
            }
            else
            {
                _logger.LogWarning("Clic sur une pièce jointe sans pièce jointe associée");
            }
        }
        catch (Exception ex)
        {
            _logger.LogWarning("Pièce jointe non enregistrée ({Error})", ex.GetType().Name);
        }
    }
}
