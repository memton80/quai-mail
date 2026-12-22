using System.Runtime.InteropServices.WindowsRuntime;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.UI.Xaml.Controls;
using QuaiMail.App.Localization;
using QuaiMail.App.Services;
using QuaiMail.App.Views;
using QuaiMail.Core;
using QuaiMail.Core.Accounts;
using QuaiMail.Core.Cache;
using QuaiMail.Core.Drafts;
using QuaiMail.Core.Mail;
using QuaiMail.Core.Safety;
using QuaiMail.Core.Services;
using QuaiMail.Core.Storage;
using QuaiMail.Core.Updates;
using QuaiMail.Core.ViewModels;

namespace QuaiMail.App;

/// <summary>
/// Test de fumée lancé par le CI : <c>QuaiMail.exe --smoke-test &lt;dossier&gt;</c>.
/// Ouvre la fenêtre, les réglages, le thème sombre, un brouillon simulé et la question « Garder ce brouillon ? »,
/// l'état de la fenêtre noté puis restauré, l'ajout d'un compte (serveur de test en mémoire, coffre de Windows), ses
/// dossiers et ses mails par pages, le cache vidé, le retrait du compte, le bandeau de mise à jour ; enregistre des
/// captures, puis quitte avec le code 0 (fichier <c>smoke-ok.txt</c>) ou 1 (fichier <c>smoke-error.txt</c>). Données
/// dans un dossier jetable ; jamais de vrai compte mail, aucune connexion réseau.
/// </summary>
internal static class SmokeTest
{
    private const string Switch = "--smoke-test";
    private const string UpdateSwitch = "--update-test";

    /// <summary>Version « plus récente » des tests : jamais publiée pour de vrai.</summary>
    public const string ReleaseTag = "v99.0.0";
    private static readonly TimeSpan StepTimeout = TimeSpan.FromSeconds(30);

    public static bool TryGetOutputDirectory(out string directory)
    {
        var args = Environment.GetCommandLineArgs();
        var index = Array.FindIndex(args, a => string.Equals(a, Switch, StringComparison.OrdinalIgnoreCase));
        if (index < 0)
        {
            directory = string.Empty;
            return false;
        }

        directory = index + 1 < args.Length
            ? Path.GetFullPath(args[index + 1])
            : Path.Combine(Path.GetTempPath(), "quaimail-smoke");
        return true;
    }

    /// <summary>
    /// Mise à jour en place (CI, repris de Quai) : <c>QuaiMail.exe --update-test &lt;dossier&gt; &lt;installateur&gt;</c>.
    /// Quai Mail, installé, avec un brouillon ouvert et un état de fenêtre, se voit proposer cet installateur comme
    /// nouvelle version, le télécharge, le vérifie, garde le brouillon, le lance en mode silencieux et se ferme ; le
    /// workflow vérifie ensuite que l'installateur a réussi, a relancé Quai Mail, et que l'état de la fenêtre (brouillon
    /// compris) a été restauré.
    /// </summary>
    public static bool TryGetUpdateTest(out string directory, out string installer)
    {
        var args = Environment.GetCommandLineArgs();
        var index = Array.FindIndex(args, a => string.Equals(a, UpdateSwitch, StringComparison.OrdinalIgnoreCase));
        var found = index >= 0 && index + 2 < args.Length;
        directory = found ? Path.GetFullPath(args[index + 1]) : string.Empty;
        installer = found ? Path.GetFullPath(args[index + 2]) : string.Empty;
        return found;
    }

    public static void IsolateData(string directory) =>
        Environment.SetEnvironmentVariable(AppPaths.DataDirectoryVariable, Path.Combine(directory, "data"));

    public static async Task RunAsync(MainWindow window, IServiceProvider services, ILogger logger, string directory)
    {
        var report = new List<string>();
        var hwnd = WinRT.Interop.WindowNative.GetWindowHandle(window);
        try
        {
            Directory.CreateDirectory(directory);
            await Task.Delay(1500);
            Check(window.Title == AppInfo.DisplayName, $"titre de la fenêtre « {window.Title} »");
            Check(Loc.Get("App_Title") == AppInfo.DisplayName, "ressources .resw non chargées (clé affichée telle quelle)");
            await CaptureAsync(hwnd, directory, "1-accueil.png", report);

            var dialogs = services.GetRequiredService<DialogService>();
            var settings = services.GetRequiredService<SettingsViewModel>();
            var shell = services.GetRequiredService<ShellViewModel>();

            // Réglages, puis thème sombre.
            var settingsDialog = window.ShowSettingsAsync();
            await WaitForAsync(() => dialogs.Current is not null, "ouverture des réglages");
            await Task.Delay(800);
            await CaptureAsync(hwnd, directory, "2-reglages.png", report);
            dialogs.Current?.Hide();
            await WithTimeout(settingsDialog, "fermeture des réglages");
            Check(settings.BlockRemoteImages, "images distantes bloquées par défaut");
            Check(settings.CheckForUpdates, "recherche des mises à jour active par défaut");

            // Agent de notification : proposé, actif par défaut ; le couper l'arrête et le retire du démarrage de Windows
            // (agent factice ici : ni registre ni processus touchés).
            var agent = (SmokeBackgroundAgent)services.GetRequiredService<Core.Agent.IBackgroundAgent>();
            Check(settings.AgentAvailable && settings.BackgroundAgent, "agent de notification proposé et actif par défaut");
            settings.AgentAutoStart = true;
            Check(agent.IsAutoStartEnabled, "lancement de l'agent avec Windows activé depuis les réglages");
            settings.BackgroundAgent = false;
            Check(agent.Stops == 1 && !agent.IsAutoStartEnabled && !settings.AgentAutoStart, "agent coupé : arrêté et retiré du démarrage de Windows");
            settings.BackgroundAgent = true;
            report.Add("Agent de notification : réglages OK (actif par défaut, coupé = arrêté et retiré du démarrage)");

            Check(services.GetRequiredService<ISettingsService>().Current.UndoSendSeconds == 10 && settings.UndoSendIndex == 2, "dix secondes pour annuler un envoi par défaut");
            settings.UndoSendIndex = 0;

            settings.ThemeIndex = 2;
            await Task.Delay(1000);
            await CaptureAsync(hwnd, directory, "3-sombre.png", report);
            settings.ThemeIndex = 0;

            // Taille et position : notées telles quelles, pour le prochain lancement (l'écran du CI ne fait que 1024 px de large).
            var (position, size) = (window.AppWindow.Position, window.AppWindow.Size);
            window.AppWindow.MoveAndResize(new Windows.Graphics.RectInt32(40, 30, 900, 680));
            await Task.Delay(500);
            window.SavePlacement();
            var placement = services.GetRequiredService<ISettingsService>().Current.Window;
            Check(placement is { X: 40, Y: 30, Width: 900, Height: 680, IsMaximized: false }, $"place de la fenêtre notée : {placement}");
            window.AppWindow.MoveAndResize(new Windows.Graphics.RectInt32(position.X, position.Y, size.Width, size.Height));
            await Task.Delay(300);
            report.Add("Fenêtre : taille et position notées dans les réglages");

            await DraftAsync(shell, dialogs, services.GetRequiredService<DraftStore>(), hwnd, directory, report);
            await WindowStateAsync(shell, services.GetRequiredService<AppPaths>(), report);
            await AccountsAsync(window, services, dialogs, hwnd, directory, report);
            await BrowserSignInAsync(window, services, dialogs, hwnd, directory, report);
            await UpdateBannerAsync(window, services, hwnd, directory, report);

            report.Add("Test de fumée : OK");
            File.WriteAllLines(Path.Combine(directory, "smoke-report.txt"), report);
            File.WriteAllText(Path.Combine(directory, "smoke-ok.txt"), "ok");
            logger.LogInformation("Test de fumée réussi");
            Environment.Exit(0);
        }
        catch (Exception ex)
        {
            logger.LogError(ex, "Test de fumée en échec");
            report.Add("ÉCHEC : " + ex.Message);
            TryWrite(Path.Combine(directory, "smoke-report.txt"), string.Join(Environment.NewLine, report));
            try
            {
                await CaptureAsync(hwnd, directory, "echec.png", report);
            }
            catch (Exception)
            {
                // La capture d'échec est un plus : son absence ne change rien au diagnostic.
            }

            Fail(directory, ex);
        }
    }

    /// <summary>
    /// Mise à jour en place : brouillon ouvert et état de fenêtre simulés, bandeau, téléchargement vérifié,
    /// « Garder ce brouillon ? » (Garder), installation silencieuse, fermeture. La suite (installateur, relance,
    /// état restauré) est vérifiée par le workflow.
    /// </summary>
    public static async Task RunUpdateAsync(MainWindow window, IServiceProvider services, ILogger logger, string directory)
    {
        var report = new List<string>();
        var hwnd = WinRT.Interop.WindowNative.GetWindowHandle(window);
        try
        {
            Directory.CreateDirectory(directory);
            await Task.Delay(1500);

            // État de la fenêtre et brouillon en cours pendant la mise à jour : la nouvelle version doit les restaurer.
            var shell = services.GetRequiredService<ShellViewModel>();
            shell.SelectedAccountId = "compte-de-test";
            shell.SelectedFolderPath = "INBOX";
            shell.OpenMessageId = "1";
            var draft = new Draft { Subject = "Brouillon gardé pendant la mise à jour", Body = "Texte du test de la mise à jour." };
            shell.OpenDraft(draft);

            var banner = services.GetRequiredService<UpdateBannerViewModel>();
            await banner.CheckAsync();
            Check(banner.IsOpen, "le bandeau ne propose pas la nouvelle version");
            Check(banner.CanInstallInPlace, "Quai Mail, lancé depuis son installation, ne propose pas la mise à jour en place (installation non reconnue ?)");
            await Task.Delay(500);
            await CaptureAsync(hwnd, directory, "update-available.png", report);

            // Un clic : téléchargement (capturé en cours), vérification, « Garder ce brouillon ? », installation, fermeture.
            var dialogs = services.GetRequiredService<DialogService>();
            var update = banner.ActAsync();
            await WaitForAsync(() => !banner.IsDownloading || banner.Progress >= 25, "téléchargement de la mise à jour");
            if (banner.IsDownloading)
            {
                await CaptureAsync(hwnd, directory, "update-downloading.png", report);
            }

            await WaitForAsync(() => dialogs.Current is not null || update.IsCompleted, "question « Garder ce brouillon ? » avant la mise à jour");
            Check(dialogs.Current is not null, $"pas de question sur le brouillon avant la mise à jour ({banner.Message})");
            Check(dialogs.Current!.Title as string == Loc.Get("KeepDraft_Title"), $"question inattendue : « {dialogs.Current.Title} »");
            await Task.Delay(500);
            await CaptureAsync(hwnd, directory, "update-draft.png", report);

            logger.LogInformation("Test de la mise à jour : brouillon gardé, installation lancée");
            dialogs.Choose(ContentDialogResult.Primary);
            await update;
            Check(!banner.HasFailed, $"mise à jour en échec : {banner.Message}");

            // Normalement, Quai Mail est déjà en train de se fermer pour laisser la place à l'installateur.
            File.WriteAllLines(Path.Combine(directory, "smoke-report.txt"), report);
        }
        catch (Exception ex)
        {
            logger.LogError(ex, "Test de la mise à jour en échec");
            TryWrite(Path.Combine(directory, "smoke-report.txt"), string.Join(Environment.NewLine, report));
            Fail(directory, ex);
        }
    }

    /// <summary>
    /// Brouillon simulé (aucun mail n'est envoyé) : carte « Brouillon en cours », puis « Garder ce brouillon ? » :
    /// Annuler le laisse ouvert, Garder l'enregistre sur le disque.
    /// </summary>
    private static async Task DraftAsync(ShellViewModel shell, DialogService dialogs, DraftStore drafts, IntPtr hwnd, string directory, List<string> report)
    {
        var draft = new Draft { Subject = "Brouillon du test de fumée", Body = "Bonjour,\n\nTexte de test." };
        shell.OpenDraft(draft);
        Check(shell.HasDraft && shell.DraftTitle == draft.Subject, $"brouillon ouvert : « {shell.DraftTitle} »");
        await Task.Delay(600);
        await CaptureAsync(hwnd, directory, "4-brouillon.png", report);

        // Annuler : rien ne change.
        var closing = shell.ConfirmCloseDraftAsync();
        await WaitForAsync(() => dialogs.Current is not null, "question « Garder ce brouillon ? »");
        Check(dialogs.Current!.Title as string == Loc.Get("KeepDraft_Title"), $"titre de la question : « {dialogs.Current.Title} »");
        await Task.Delay(600);
        await CaptureAsync(hwnd, directory, "5-garder-brouillon.png", report);
        dialogs.Choose(ContentDialogResult.None);
        Check(!await WithTimeout(closing, "Annuler"), "« Annuler » doit laisser la fenêtre ouverte");
        Check(shell.CurrentDraft == draft, "brouillon toujours ouvert après « Annuler »");
        Check(drafts.Load(draft.Id) is null, "rien d'enregistré après « Annuler »");

        // Garder : enregistré sur le disque.
        closing = shell.ConfirmCloseDraftAsync();
        await WaitForAsync(() => dialogs.Current is not null, "question « Garder ce brouillon ? » (2)");
        dialogs.Choose(ContentDialogResult.Primary);
        Check(await WithTimeout(closing, "Garder"), "« Garder » doit permettre de fermer");
        Check(drafts.Load(draft.Id)?.Body == draft.Body, "brouillon gardé relu à l'identique");
        report.Add("Brouillon : « Garder ce brouillon ? » affiché ; Annuler le laisse ouvert, Garder l'enregistre");

        drafts.Delete(draft.Id);
        shell.CurrentDraft = null;
        await Task.Delay(300);
    }

    /// <summary>État de la fenêtre noté (comme avant une mise à jour), puis restauré une seule fois.</summary>
    private static async Task WindowStateAsync(ShellViewModel shell, AppPaths paths, List<string> report)
    {
        shell.SelectedAccountId = "compte-de-test";
        shell.SelectedFolderPath = "INBOX";
        shell.OpenMessageId = "7";
        Check(await WithTimeout(shell.PrepareForUpdateAsync(), "état de la fenêtre"), "état de la fenêtre noté sans question (pas de brouillon)");
        Check(File.Exists(paths.ReopenAfterUpdateFile), "updates/reopen.txt absent");

        shell.SelectedAccountId = null;
        shell.SelectedFolderPath = null;
        shell.OpenMessageId = null;
        Check(shell.RestoreAfterUpdate(), "état de la fenêtre non restauré");
        Check(shell is { SelectedAccountId: "compte-de-test", SelectedFolderPath: "INBOX", OpenMessageId: "7" }, "état de la fenêtre restauré inexact");
        Check(!File.Exists(paths.ReopenAfterUpdateFile), "updates/reopen.txt non effacé après restauration");
        Check(!shell.RestoreAfterUpdate(), "état de la fenêtre restauré deux fois");
        report.Add("État de la fenêtre : noté dans updates/reopen.txt, restauré une fois, puis effacé");

        shell.SelectedAccountId = null;
        shell.SelectedFolderPath = null;
        shell.OpenMessageId = null;
    }

    /// <summary>
    /// Comptes (serveur de test en mémoire, aucun réseau) : formulaire, mot de passe refusé puis accepté, mot de passe
    /// dans le coffre de Windows et nulle part ailleurs, dossiers, mails par pages, sous-dossier, cache vidé et
    /// reconstruit, retrait du compte après confirmation.
    /// </summary>
    private static async Task AccountsAsync(MainWindow window, IServiceProvider services, DialogService dialogs, IntPtr hwnd, string directory, List<string> report)
    {
        var mailbox = window.Mailbox;
        var messages = window.Messages;
        await WaitForAsync(() => !mailbox.IsRefreshing, "chargement des comptes");
        Check(mailbox.HasNoAccount, "aucun compte attendu au départ");

        var adding = window.AddAccountAsync();
        await WaitForAsync(() => dialogs.Current is AccountDialog, "formulaire d'ajout de compte");
        var editor = ((AccountDialog)dialogs.Current!).Editor;
        editor.Address = "camille@example.org";
        editor.DisplayName = "Camille";
        await WithTimeout(editor.DetectAsync(), "détection des réglages");
        Check(editor is { ImapHost: "imap.example.org", ImapPort: 993d, SmtpHost: "smtp.example.org", ShowServerSettings: true }, $"réglages supposés : {editor.ImapHost}:{editor.ImapPort}");

        // Mot de passe refusé : rien n'est enregistré, l'erreur est claire.
        editor.Password = "mauvais mot de passe";
        Check(await WithTimeout(editor.SaveAsync(), "vérification refusée") is null, "un mot de passe refusé ne doit rien enregistrer");
        Check(editor.HasError && mailbox.HasNoAccount, "erreur affichée, aucun compte ajouté");
        await Task.Delay(800);
        await CaptureAsync(hwnd, directory, "7-ajout-compte.png", report);

        editor.Password = SmokeMailService.Password;
        Check(await WithTimeout(editor.SaveAsync(), "vérification acceptée") is not null, $"compte non enregistré : {editor.ErrorMessage}");
        dialogs.Current?.Hide();
        var account = await WithTimeout(adding, "ajout du compte") ?? throw new InvalidOperationException("Compte ajouté introuvable.");

        var credentials = services.GetRequiredService<ICredentialStore>();
        var paths = services.GetRequiredService<AppPaths>();
        Check(credentials.GetPassword(account.Id) == SmokeMailService.Password, "mot de passe absent du coffre de Windows");
        Check(!File.ReadAllText(paths.AccountsFile).Contains(SmokeMailService.Password, StringComparison.Ordinal), "mot de passe écrit dans accounts.json");
        report.Add("Compte : vérifié, enregistré sans mot de passe dans accounts.json, mot de passe dans le coffre de Windows");

        await WaitForAsync(() => mailbox.Items.Count == 7 && !messages.IsLoading && messages.Messages.Count == MessageListViewModel.PageSize, "dossiers et premiers mails");
        Check(mailbox.SelectedItem is { Role: FolderRole.Inbox }, "boîte de réception choisie après l'ajout");
        Check(messages.HasMore && messages.Messages[0].Uid == 120, "mails du plus récent au plus ancien");
        await WaitForAsync(() => messages.Messages.All(m => m.HasPreview) && messages.Messages[0].HasAttachments, "aperçus et trombone dans la liste");
        await Task.Delay(1000);
        await CaptureAsync(hwnd, directory, "8-boite-de-reception.png", report);

        // « Modifier ce compte… » : même formulaire, rempli, mot de passe laissé vide (inchangé).
        var editing = window.EditAccountAsync(account.Id);
        await WaitForAsync(() => dialogs.Current is AccountDialog { Editor.IsEditing: true }, "formulaire de modification du compte");
        var edited = ((AccountDialog)dialogs.Current!).Editor;
        Check(edited is { Address: "camille@example.org", DisplayName: "Camille", Password: "" } && edited.ImapHost == account.Imap.Host, "formulaire de modification non rempli");
        edited.DisplayName = "Camille Martin";
        edited.Signature = "Camille Martin\r06 00 00 00 00";
        await Task.Delay(800);
        await CaptureAsync(hwnd, directory, "7-modifier-compte.png", report);
        Check(await WithTimeout(edited.SaveAsync(), "compte modifié") is not null, $"modification refusée : {edited.ErrorMessage}");
        dialogs.Current?.Hide();
        account = await WithTimeout(editing, "modification du compte") ?? throw new InvalidOperationException("Compte modifié introuvable.");
        Check(mailbox.Items[0].Title == "Camille Martin" && credentials.GetPassword(account.Id) == SmokeMailService.Password, "nom non mis à jour, ou mot de passe perdu");
        await WaitForAsync(() => !messages.IsLoading && messages.Messages.Count == MessageListViewModel.PageSize, "liste après la modification du compte");
        report.Add("Modifier un compte : formulaire rempli, nom changé, mot de passe gardé");

        await ReadingAsync(window, services, dialogs, hwnd, directory, report);
        await ComposeAsync(window, services, dialogs, hwnd, directory, report);
        await SignedMailAsync(window, services, dialogs, account, hwnd, directory, report);

        await WithTimeout(messages.LoadMoreCommand.ExecuteAsync(null), "mails plus anciens");
        Check(messages.Messages.Count == 2 * MessageListViewModel.PageSize, $"page suivante : {messages.Messages.Count} mails");

        mailbox.SelectedItem = mailbox.Items.First(i => i.Folder?.FullName == "Archives/2026");
        await WaitForAsync(() => !messages.IsLoading && messages.Messages.Count == 1 && messages.Title == "2026", "sous-dossier");
        report.Add($"Dossiers : {mailbox.Items.Count - 1}, mails par pages de {MessageListViewModel.PageSize}, sous-dossier : OK");

        // Le mail du sous-dossier est signé par un correspondant : bandeau de signature, clé cherchée.
        await SignedReceivedAsync(window, services, account, hwnd, directory, report);

        // Cache : effacé, il se reconstruit depuis le serveur.
        var cache = services.GetRequiredService<MailCache>();
        Check(cache.GetFolders(account.Id).Count == 6, "dossiers en cache");
        await WithTimeout(mailbox.ClearCacheAsync(), "vider le cache");
        await WaitForAsync(() => !messages.IsLoading && messages.Messages.Count == 1, "dossier rechargé après le cache vidé");
        Check(cache.GetFolders(account.Id).Count == 6, "cache reconstruit");
        report.Add("Cache : vidé puis reconstruit depuis le serveur");

        await ComfortAsync(window, services, dialogs, account, hwnd, directory, report);

        // Retrait du compte : confirmation, puis plus rien de local (coffre compris).
        var removing = mailbox.RemoveAccountAsync(account.Id);
        await WaitForAsync(() => dialogs.Current is not null, "confirmation du retrait du compte");
        await Task.Delay(600);
        await CaptureAsync(hwnd, directory, "9-retirer-compte.png", report);
        dialogs.Choose(ContentDialogResult.Primary);
        Check(await WithTimeout(removing, "retrait du compte"), "compte non retiré");
        Check(mailbox.HasNoAccount && credentials.GetPassword(account.Id) is null && cache.GetFolders(account.Id).Count == 0, "le compte retiré a laissé des traces");
        report.Add("Retrait du compte : confirmé, réglages, mot de passe et cache effacés");
    }

    /// <summary>
    /// Lecture dans la WebView2 verrouillée, avec un mail piégé (script, cadre, formulaire, pixel espion, lien trompeur,
    /// exécutable joint) : réglages verrouillés, rien ne sort de l'hôte local, navigation forcée annulée, lien ouvert
    /// seulement après confirmation (refusée ici), images distantes seulement sur demande, pièces jointes enregistrées
    /// sur demande (l'exécutable après un avertissement, refusé ici), lu / non lu et étoile.
    /// </summary>
    private static async Task ReadingAsync(MainWindow window, IServiceProvider services, DialogService dialogs, IntPtr hwnd, string directory, List<string> report)
    {
        var view = window.Reader;
        var reader = view.Reader;
        var messages = window.Messages;
        var launcher = (SmokeLauncher)services.GetRequiredService<ILauncher>();
        var mail = (SmokeMailService)services.GetRequiredService<IMailService>();
        services.GetRequiredService<FileDialogs>().SmokeDirectory = directory;

        await WaitForAsync(() => view.IsReady, "WebView2 de lecture prête");
        Check(
            view.Settings is
            {
                IsScriptEnabled: false, IsWebMessageEnabled: false, AreDevToolsEnabled: false, AreDefaultContextMenusEnabled: false,
                AreBrowserAcceleratorKeysEnabled: false, IsGeneralAutofillEnabled: false, IsPasswordAutosaveEnabled: false,
                IsPinchZoomEnabled: false, AreHostObjectsAllowed: false, AreDefaultScriptDialogsEnabled: false,
            },
            "WebView2 de lecture non verrouillée");

        messages.SelectedMessage = messages.Messages.First(m => m.Uid == SmokeMailService.TrappedUid);
        await WaitForAsync(() => reader.Content is { Uid: SmokeMailService.TrappedUid } && view.LoadedPage is not null, "mail piégé affiché");
        Check(reader.Subject == "Votre facture de novembre", $"objet affiché : « {reader.Subject} »");
        Check(reader.BlockedImages >= 1 && reader.OffersImages, $"images distantes bloquées : {reader.BlockedImages}");
        Check(reader.Attachments.Count == 2 && !reader.Attachments[0].IsExecutable && reader.Attachments[1].IsExecutable, "pièces jointes");
        await WaitForAsync(() => mail.FlagChanges.Contains((SmokeMailService.TrappedUid, true, null)) && messages.Messages[0].IsRead, "mail marqué lu");
        await WaitForAsync(() => view.ServedRequests >= 2, "page et image jointe servies par l'hôte local");
        await Task.Delay(1200);
        Check(view.RefusedRequests.Count == 0, $"requêtes vers l'extérieur : {string.Join(", ", view.RefusedRequests)}");

        // Mode méfiant : contrôles DMARC en échec et lien trompeur ; « Faire confiance » n'est pas proposé.
        Check(reader is { Sender: Core.Safety.SenderStatus.Spoofed, HasSafetyNotice: true, CanTrustSender: false }, $"mode méfiant du mail piégé : {reader.Sender}");
        Check(reader.SafetyMessage.Contains("evil.example", StringComparison.Ordinal), "lien trompeur non signalé dans le bandeau");
        await CaptureAsync(hwnd, directory, "10-lecture.png", report);
        report.Add($"Lecture : mail piégé affiché, {reader.BlockedImages} image(s) distante(s) bloquée(s), {view.ServedRequests} ressources locales, aucune requête vers l'extérieur");

        // Navigation vers une autre adresse : annulée. (Demandée par l'application elle-même, WebView2 la compte comme
        // un geste de l'utilisateur : la confirmation apparaît alors, et un refus n'ouvre rien.)
        var cancelled = view.CancelledNavigations;
        var page = view.LoadedPage;
        view.TryNavigate("https://evil.example/");
        await WaitForAsync(() => view.CancelledNavigations > cancelled, "navigation annulée");
        await Task.Delay(500);
        if (dialogs.Current is not null)
        {
            dialogs.Choose(ContentDialogResult.None);
            await WaitForAsync(() => dialogs.Current is null, "confirmation refusée");
        }

        Check(launcher.Opened.Count == 0 && view.LoadedPage == page, "la navigation a quitté la page du mail");

        // Lien trompeur : la confirmation montre l'adresse réelle ; refusée, rien ne s'ouvre.
        var link = reader.OpenLinkAsync(new Uri("https://evil.example/connexion"));
        await WaitForAsync(() => dialogs.Current is not null, "confirmation avant d'ouvrir un lien");
        await Task.Delay(500);
        await CaptureAsync(hwnd, directory, "11-lien.png", report);
        dialogs.Choose(ContentDialogResult.None);
        Check(!await WithTimeout(link, "lien refusé"), "lien ouvert malgré le refus");
        Check(launcher.Opened.Count == 0, "le navigateur a été ouvert");
        report.Add("Liens : navigation forcée annulée, lien ouvert seulement après confirmation (refusée)");

        // Images distantes sur demande (aucun réseau pendant le test : demandées, puis refusées localement).
        view.OfflineImages = true;
        reader.ShowImagesCommand.Execute(null);
        await WaitForAsync(() => view.AllowedRemoteImages > 0, "images distantes demandées");
        Check(!reader.OffersImages, "bandeau des images encore affiché");
        report.Add($"Images distantes : chargées seulement après « Afficher les images » ({view.AllowedRemoteImages} demandée(s))");

        // Pièces jointes : enregistrement d'un bloc ; exécutable signalé (refusé ici), jamais ouvert. Le vrai bouton est
        // cliqué : l'élément doit lui arriver (ItemsRepeater ne remplit pas DataContext quand le modèle utilise x:Bind).
        var first = reader.Attachments[0];
        var saved = Path.Combine(directory, first.FileName);
        await ClickAsync(view, (Button b) => b.Tag is Core.Reading.AttachmentInfo { Index: 0 }, "bouton de la pièce jointe");
        var safety = services.GetRequiredService<AttachmentSafety>();
        await WaitForAsync(() => File.Exists(saved) && safety.LastMarkedByWindows, "pièce jointe enregistrée par son bouton");
        Check(File.ReadAllText(saved) == "%PDF-1.7 facture de test", "pièce jointe enregistrée à l'identique");

        // Marque du web posée par le gestionnaire de pièces jointes de Windows (antivirus, SmartScreen à l'ouverture).
        var zone = File.ReadAllText(saved + ":Zone.Identifier");
        Check(zone.Contains("ZoneId=3", StringComparison.Ordinal), $"marque du web absente ou inattendue : {zone.ReplaceLineEndings(" | ")}");
        Check(services.GetRequiredService<AttachmentSafety>().LastMarkedByWindows, "marque du web écrite sans le gestionnaire de pièces jointes de Windows");
        report.Add("Pièces jointes : marque du web posée par Windows (zone Internet), antivirus et SmartScreen à l'ouverture");
        var executable = reader.SaveAttachmentAsync(reader.Attachments[1]);
        await WaitForAsync(() => dialogs.Current is not null, "avertissement avant d'enregistrer un exécutable");
        await Task.Delay(500);
        await CaptureAsync(hwnd, directory, "12-piece-jointe.png", report);
        dialogs.Choose(ContentDialogResult.None);
        Check(await WithTimeout(executable, "exécutable refusé") is null && !File.Exists(Path.Combine(directory, "mise-a-jour.exe")), "exécutable enregistré malgré le refus");
        report.Add("Pièces jointes : enregistrée à l'identique ; exécutable signalé, rien enregistré sans accord");

        // « Tout enregistrer » : une seule question pour l'exécutable, puis tout dans le dossier choisi, sans rien remplacer.
        var folder = Path.Combine(directory, "tout");
        Directory.CreateDirectory(folder);
        File.WriteAllText(Path.Combine(folder, first.FileName), "déjà là");
        services.GetRequiredService<FileDialogs>().SmokeFolder = folder;
        var everything = reader.SaveAllAttachmentsAsync();
        await WaitForAsync(() => dialogs.Current is not null, "avertissement avant de tout enregistrer");
        dialogs.Choose(ContentDialogResult.Primary);
        Check(await WithTimeout(everything, "tout enregistrer") == 2 && reader.HasSaveStatus, $"tout enregistrer : {reader.SaveStatus}");
        Check(File.ReadAllText(Path.Combine(folder, first.FileName)) == "déjà là" && Directory.GetFiles(folder).Length == 3, "tout enregistrer a remplacé un fichier existant");
        await Task.Delay(500);
        await CaptureAsync(hwnd, directory, "12-tout-enregistrer.png", report);
        report.Add("Pièces jointes : « Tout enregistrer » dans un dossier, sans rien remplacer");

        // Étoile, puis non lu : la liste et le compteur suivent.
        await reader.ToggleFlagCommand.ExecuteAsync(null);
        await reader.ToggleReadCommand.ExecuteAsync(null);
        Check(messages.Messages[0] is { IsFlagged: true, IsRead: false }, "étoile et non lu dans la liste");
        Check(mail.FlagChanges.Contains((SmokeMailService.TrappedUid, null, true)) && mail.FlagChanges.Contains((SmokeMailService.TrappedUid, false, null)), "drapeaux envoyés au serveur");
        report.Add("Lu / non lu et étoile : OK");

        // Le mail entier dans un fichier .eml.
        var eml = await WithTimeout(reader.ExportAsync(), "mail enregistré en .eml");
        Check(eml is not null && File.ReadAllText(eml).Contains("Authentication-Results: mx.example.org", StringComparison.Ordinal), $"mail non enregistré : {eml}");
        report.Add("Mail enregistré en .eml, tel que reçu");
        var headers = reader.ShowHeadersAsync();
        await WaitForAsync(() => dialogs.Current is { Content: TextBox }, "en-têtes complets");
        Check(((TextBox)dialogs.Current!.Content).Text.Contains("dmarc=fail", StringComparison.Ordinal), "en-têtes incomplets");
        await Task.Delay(500);
        await CaptureAsync(hwnd, directory, "12-en-tetes.png", report);
        dialogs.Choose(ContentDialogResult.None);
        await WithTimeout(headers, "en-têtes refermés");

        // Texte agrandi (la page est refaite), puis impression (ici dans un PDF : la même page, sans boîte de dialogue).
        bool IsShown() => view.LoadedPage is { } shown && shown.EndsWith("/" + reader.PageNumber, StringComparison.Ordinal);
        reader.LargerTextCommand.Execute(null);
        await WaitForAsync(IsShown, "mail affiché en plus grand");
        Check(reader.Page!.Contains("mail-text-110", StringComparison.Ordinal), "taille du texte inchangée");
        await Task.Delay(500);
        await CaptureAsync(hwnd, directory, "12-texte-agrandi.png", report);
        reader.ResetTextSizeCommand.Execute(null);
        await WaitForAsync(IsShown, "mail à sa taille normale");
        var pdf = Path.Combine(directory, "impression.pdf");
        Check(await WithTimeout(view.PrintToPdfAsync(pdf), "impression") && new FileInfo(pdf).Length > 2000, "impression vide");
        report.Add($"Taille du texte et impression : OK (PDF de {new FileInfo(pdf).Length} octets)");

        // Recherche dans le mail : les mots trouvés sont comptés et surlignés ; absent, rien.
        view.OpenFind();
        await view.FindAsync("facture");
        await WaitForAsync(() => view.FindMatches >= 2, "mots trouvés dans le mail");
        await Task.Delay(500);
        await CaptureAsync(hwnd, directory, "12-recherche-dans-le-mail.png", report);
        var matches = view.FindMatches;

        // L'en-tête réservé au papier (expéditeur, date…) est caché par mail.css : introuvable à l'écran, sinon la feuille
        // de style n'est pas appliquée.
        await view.FindAsync("contact1@example.org");
        await Task.Delay(800);
        Check(view.FindMatches == 0, "feuille de style des mails (mail.css) non appliquée : l'en-tête d'impression se voit à l'écran");
        await view.FindAsync("introuvable");
        await WaitForAsync(() => view.FindMatches == 0, "mot absent du mail");
        view.CloseFind();
        report.Add($"Recherche dans le mail : « facture » trouvé {matches} fois");

        // Un mail dans sa propre fenêtre : même lecture verrouillée ; le volet ne bouge pas ; refermée, tout continue.
        var other = messages.Messages.First(m => m.Uid == 113);
        var detached = await WithTimeout(window.OpenInWindowAsync(other), "fenêtre de mail") ?? throw new InvalidOperationException("Fenêtre de mail non ouverte.");
        await WaitForAsync(() => detached.Reader.LoadedPage is not null && detached.Reader.Reader.Content?.Uid == 113, "mail affiché dans sa fenêtre");
        Check(detached.Reader.Settings is { IsScriptEnabled: false, AreDevToolsEnabled: false } && other.IsRead, "fenêtre de mail non verrouillée, ou mail resté non lu");
        Check(reader.Uid == SmokeMailService.TrappedUid && window.MessageWindowCount == 1, "le volet de lecture a changé");
        await Task.Delay(800);
        await CaptureAsync(WinRT.Interop.WindowNative.GetWindowHandle(detached), directory, "12-fenetre-de-mail.png", report);
        detached.Close();
        await WaitForAsync(() => window.MessageWindowCount == 0, "fenêtre de mail refermée");
        await Task.Delay(300);
        Check(view.IsReady, "volet de lecture arrêté avec la fenêtre de mail");
        report.Add("Mail dans sa propre fenêtre : affiché, verrouillé, refermé");

        // Thème sombre : le mail piégé choisit ses couleurs et reste sur fond clair ; un mail en texte simple suit le thème.
        var theme = services.GetRequiredService<SettingsViewModel>();
        theme.ThemeIndex = 2;
        await Task.Delay(1000);
        var withColors = await WithTimeout(view.BrightnessAsync(), "clarté d'un mail avec ses couleurs");
        await CaptureAsync(hwnd, directory, "12-mail-avec-couleurs-theme-sombre.png", report);
        messages.SelectedMessage = messages.Messages.First(m => m.Uid == 119);
        await WaitForAsync(() => reader.Content?.Uid == 119 && IsShown(), "mail en texte simple");
        await Task.Delay(1000);
        var plain = await WithTimeout(view.BrightnessAsync(), "clarté d'un mail en texte simple");
        await CaptureAsync(hwnd, directory, "12-mail-simple-theme-sombre.png", report);
        Check(withColors > 170 && plain < 90, $"thème sombre : clarté {withColors:0} pour un mail avec ses couleurs (clair attendu), {plain:0} pour un mail simple (sombre attendu)");
        theme.ThemeIndex = 0;
        await Task.Delay(500);
        report.Add($"Thème sombre : mail avec ses couleurs sur fond clair ({withColors:0}), mail simple sur fond sombre ({plain:0})");

        // Invitation d'agenda : lue (la bibliothèque iCalendar survit à la publication réduite), réponse préparée, jamais envoyée.
        messages.SelectedMessage = messages.Messages.First(m => m.Uid == SmokeMailService.InvitationUid);
        await WaitForAsync(() => reader.Content?.Uid == SmokeMailService.InvitationUid && !reader.IsLoading, "mail avec une invitation");
        Check(reader is { HasInvitation: true, CanAnswerInvitation: true } && reader.InvitationMessage!.Contains("Salle 2", StringComparison.Ordinal), $"invitation non lue : {reader.InvitationMessage}");
        await Task.Delay(600);
        await CaptureAsync(hwnd, directory, "12-invitation.png", report);
        await WithTimeout(reader.AcceptInvitationCommand.ExecuteAsync(null), "réponse à l'invitation");
        Check(window.Composer is { IsOpen: true, HasCalendar: true } && window.Composer.Draft!.Calendar!.Contains("PARTSTAT=ACCEPTED", StringComparison.Ordinal), "réponse à l'invitation non préparée");
        await Task.Delay(500);
        await CaptureAsync(hwnd, directory, "12-reponse-invitation.png", report);
        await DiscardAsync(window.Composer, dialogs);
        Check(mail.Sent.Count == 0, "réponse à une invitation partie toute seule");
        report.Add("Invitation d'agenda : lue, réponse préparée, rien d'envoyé");
        messages.SelectedMessage = messages.Messages.First(m => m.Uid == SmokeMailService.TrappedUid);
        await WaitForAsync(() => reader.Content?.Uid == SmokeMailService.TrappedUid && !reader.IsLoading, "retour au mail piégé après l'invitation");

        // Expéditeur sûr : « Faire confiance » depuis un mail ordinaire, puis retiré dans les Réglages.
        var trusted = services.GetRequiredService<TrustedSenders>();
        var ordinary = messages.Messages.First(m => m.Uid != SmokeMailService.TrappedUid);
        messages.SelectedMessage = ordinary;
        await WaitForAsync(() => reader.Content?.Uid == ordinary.Uid && !reader.IsLoading, "mail ordinaire affiché");
        Check(reader is { Sender: Core.Safety.SenderStatus.Unknown, CanTrustSender: true, CanTrustDomain: true }, $"expéditeur inconnu : {reader.Sender}");
        reader.TrustSenderCommand.Execute(null);
        Check(reader.Sender == Core.Safety.SenderStatus.Trusted && !reader.HasSafetyNotice && trusted.Addresses.Count == 1, "expéditeur non ajouté aux expéditeurs sûrs");
        var settingsDialog = window.ShowSettingsAsync();
        await WaitForAsync(() => dialogs.Current is not null, "réglages (expéditeurs sûrs)");
        await Task.Delay(800);
        await CaptureAsync(hwnd, directory, "22-expediteurs-surs.png", report);
        var list = services.GetRequiredService<TrustedSendersViewModel>();
        Check(list.Items.Count == 1, $"expéditeurs sûrs dans les réglages : {list.Items.Count}");
        list.NewEntry = "gmail.com";
        list.AddCommand.Execute(null);
        Check(list.HasError && list.Items.Count == 1, "domaine d'une messagerie publique accepté");
        list.NewEntry = "mairie-lyon.example";
        list.AddCommand.Execute(null);
        Check(!list.HasError && list.Items.Count == 2, $"domaine non ajouté depuis les réglages : {list.ErrorMessage}");
        list.Remove(list.Items[0]);
        list.Remove(list.Items[0]);
        Check(trusted.Addresses.Count == 0 && reader.Sender == Core.Safety.SenderStatus.Unknown, "expéditeur retiré mais encore sûr");
        dialogs.Current?.Hide();
        await WithTimeout(settingsDialog, "fermeture des réglages");
        report.Add("Expéditeurs sûrs : « Faire confiance » depuis la lecture, retiré dans les Réglages ; mail piégé en mode méfiant (DMARC en échec, lien trompeur)");

        // Mail chiffré : une explication, pas une page blanche. PDF et photo envoyés « dans le corps » : proposés.
        messages.SelectedMessage = messages.Messages.First(m => m.Uid == SmokeMailService.EncryptedUid);
        await WaitForAsync(() => reader.Content?.Uid == SmokeMailService.EncryptedUid && !reader.IsLoading, "mail chiffré ouvert");
        Check(reader.IsEncrypted && reader.EncryptionMessage.Contains("encrypted.asc", StringComparison.Ordinal), $"mail chiffré non expliqué : « {reader.EncryptionMessage} »");
        await Task.Delay(800);
        await CaptureAsync(hwnd, directory, "12-mail-chiffre.png", report);
        messages.SelectedMessage = messages.Messages.First(m => m.Uid == SmokeMailService.InlineUid);
        await WaitForAsync(() => reader.Content?.Uid == SmokeMailService.InlineUid && !reader.IsLoading, "mail avec pièces jointes dans le corps");
        Check(!reader.IsEncrypted && reader.Attachments.Select(a => a.FileName).SequenceEqual(["plan.pdf", "IMG_0042.jpeg"]), $"pièces jointes dans le corps : {string.Join(", ", reader.Attachments.Select(a => a.FileName))}");
        await Task.Delay(800);
        await CaptureAsync(hwnd, directory, "12-pieces-dans-le-corps.png", report);
        report.Add("Mail chiffré expliqué ; PDF et photo envoyés « dans le corps » proposés en pièces jointes");

        // Sans connexion : un mail déjà lu se relit depuis le cache ; un mail jamais ouvert dit pourquoi il manque.
        mail.Offline = true;
        messages.SelectedMessage = messages.Messages.First(m => m.Uid == SmokeMailService.EncryptedUid);
        await WaitForAsync(() => reader.Content?.Uid == SmokeMailService.EncryptedUid && !reader.IsLoading, "mail déjà lu, relu sans connexion");
        Check(!reader.HasError && reader.IsEncrypted, "mail relu sans connexion incomplet");
        messages.SelectedMessage = messages.Messages.First(m => m.Uid == 100);
        await WaitForAsync(() => reader.HasError && !reader.IsLoading, "mail jamais lu : erreur sans connexion");
        mail.Offline = false;
        report.Add("Hors connexion : un mail déjà lu se relit depuis le cache");

        // Retour au mail piégé (la suite y répond).
        messages.SelectedMessage = messages.Messages.First(m => m.Uid == SmokeMailService.TrappedUid);
        await WaitForAsync(() => reader.Content?.Uid == SmokeMailService.TrappedUid && !reader.IsLoading, "retour au mail piégé");
    }

    /// <summary>
    /// Écrire (serveur de test en mémoire, aucun réseau, rien n'est acheminé) : réponse au mail lu (destinataire, objet,
    /// citation) puis « Garder ce brouillon ? » → Supprimer, transfert avec ses pièces jointes, nouveau message avec une
    /// pièce jointe, brouillon enregistré en local et copié dans Brouillons, destinataire invalide refusé, puis envoi par
    /// le bouton Envoyer : copie dans Envoyés, brouillon effacé partout.
    /// </summary>
    private static async Task ComposeAsync(MainWindow window, IServiceProvider services, DialogService dialogs, IntPtr hwnd, string directory, List<string> report)
    {
        var composer = window.Composer;
        var reader = window.Reader.Reader;
        var mail = (SmokeMailService)services.GetRequiredService<IMailService>();
        var drafts = services.GetRequiredService<DraftStore>();
        var files = services.GetRequiredService<FileDialogs>();
        Check(reader is { Content: not null, Account: not null }, "un mail ouvert est attendu pour y répondre");
        var shell = services.GetRequiredService<ShellViewModel>();
        var account = reader.Account!;

        // Réponse.
        Check(await WithTimeout(composer.ReplyAsync(reader.Content!, account, all: false), "réponse"), "réponse non préparée");
        Check(composer is { IsOpen: true, To: "Service client <contact1@example.org>", Subject: "Re: Votre facture de novembre" }, $"réponse : « {composer.To} » / « {composer.Subject} »");
        Check(composer.Body.Contains("> Votre facture de novembre.", StringComparison.Ordinal), "citation du mail d'origine");
        Check(composer.Draft!.Body.StartsWith("\n\n-- \nCamille Martin\n06 00 00 00 00\n\nLe ", StringComparison.Ordinal), $"signature du compte : « {composer.Draft.Body[..Math.Min(60, composer.Draft.Body.Length)]} »");
        await Task.Delay(800);
        await CaptureAsync(hwnd, directory, "13-reponse.png", report);

        // Un mail choisi pendant la rédaction : il se montre vraiment, le message passe de côté ; « Reprendre » y revient.
        composer.Body = "Texte en cours\n" + composer.Body;
        var typed = composer.Body;
        var trapped = window.Messages.Messages.First(m => m.Uid == SmokeMailService.TrappedUid);
        var other = window.Messages.Messages.First(m => m.Uid == SmokeMailService.TrappedUid - 1);
        window.Messages.SelectedMessage = other;
        await WaitForAsync(() => !window.IsComposerShown && reader.Content?.Uid == other.Uid && !reader.IsLoading, "mail choisi pendant la rédaction affiché");
        Check(composer.IsOpen && composer.Body == typed && drafts.Load(composer.Draft!.Id)?.Body == Core.Compose.MessageComposer.Normalize(typed), "message mis de côté non enregistré");
        await Task.Delay(600);
        await CaptureAsync(hwnd, directory, "13-message-de-cote.png", report);
        window.Shell.ResumeDraftCommand.Execute(null);
        await WaitForAsync(() => window.IsComposerShown, "« Reprendre » le message mis de côté");
        Check(composer.Body == typed, "texte perdu en reprenant le message");
        report.Add("Mail choisi pendant la rédaction : affiché, message en cours mis de côté puis repris sans rien perdre");
        await DiscardAsync(composer, dialogs);
        window.Messages.SelectedMessage = trapped;
        await WaitForAsync(() => reader.Content?.Uid == SmokeMailService.TrappedUid && !reader.IsLoading, "retour au mail piégé avant le transfert");

        // Transfert : les pièces jointes suivent.
        Check(await WithTimeout(composer.ForwardAsync(reader.Content!, account), "transfert"), "transfert non préparé");
        Check(composer is { Subject: "TR: Votre facture de novembre", To: "" } && composer.Attachments.Count == 2, $"transfert : « {composer.Subject} », {composer.Attachments.Count} pièce(s) jointe(s)");
        Check(composer.HasQuoted && !composer.Draft!.Quoted!.Html.Contains("<script", StringComparison.OrdinalIgnoreCase) && composer.Draft.Attachments.Count(a => a.ContentId == "logo@example.org") == 1, "transfert sans mise en forme, sans son image, ou non nettoyé");
        await Task.Delay(600);
        await CaptureAsync(hwnd, directory, "13-transfert.png", report);
        await DiscardAsync(composer, dialogs);
        Check(mail.Sent.Count == 0, "rien ne doit être envoyé sans le bouton Envoyer");
        report.Add("Réponse et transfert : préparés (destinataire, objet, citation, pièces jointes), supprimés sans rien envoyer");

        // Nouveau message, avec une pièce jointe.
        Check(await WithTimeout(composer.NewAsync(account.Id), "nouveau message"), "nouveau message non ouvert");
        composer.To = "pas-une-adresse";
        composer.Subject = "Test d'envoi de Quai Mail";
        composer.Body = "Bonjour,\nceci est un test (aucun réseau, rien n'est acheminé).";
        var file = Path.Combine(directory, "piece-jointe.txt");
        File.WriteAllText(file, "pièce jointe de test");
        files.SmokeAttachments.Add(file);
        await WithTimeout(composer.AttachCommand.ExecuteAsync(null), "pièce jointe");
        Check(composer.Attachments.Count == 1, "pièce jointe ajoutée");

        // Une pièce jointe de trop, retirée par son vrai bouton.
        var extra = Path.Combine(directory, "a-retirer.txt");
        File.WriteAllText(extra, "à retirer");
        files.SmokeAttachments.Clear();
        files.SmokeAttachments.Add(extra);
        await WithTimeout(composer.AttachCommand.ExecuteAsync(null), "deuxième pièce jointe");
        Check(composer.Attachments.Count == 2, "deuxième pièce jointe ajoutée");
        await ClickAsync(window.Content, (Button b) => b.Tag is DraftAttachment { FileName: "a-retirer.txt" }, "bouton de retrait de la pièce jointe");
        await WaitForAsync(() => composer.Attachments.Count == 1 && composer.Attachments[0].FileName == "piece-jointe.txt", "pièce jointe retirée par son bouton");
        await WithTimeout(composer.AutoSaveAsync(), "enregistrement automatique");
        var draftId = composer.Draft!.Id;
        Check(drafts.Load(draftId)?.Subject == "Test d'envoi de Quai Mail", "brouillon enregistré en local");
        Check(mail.SavedDrafts.Count >= 1, "brouillon copié dans Brouillons");
        await Task.Delay(800);
        await CaptureAsync(hwnd, directory, "14-nouveau-message.png", report);

        await WithTimeout(composer.SendCommand.ExecuteAsync(null), "envoi refusé");
        Check(composer.HasError && composer.IsOpen && mail.Sent.Count == 0, "un destinataire invalide doit tout arrêter");

        // Sans objet : prévenu, « Annuler » n'envoie rien.
        composer.To = "Destinataire <destinataire@example.org>";
        composer.Subject = string.Empty;
        var warned = composer.SendCommand.ExecuteAsync(null);
        await WaitForAsync(() => dialogs.Current is not null, "alerte « sans objet »");
        await Task.Delay(500);
        await CaptureAsync(hwnd, directory, "14-sans-objet.png", report);
        dialogs.Choose(ContentDialogResult.None);
        await WithTimeout(warned, "envoi sans objet annulé");
        Check(composer.IsOpen && mail.Sent.Count == 0, "message sans objet parti malgré « Annuler »");
        composer.Subject = "Test d'envoi de Quai Mail";
        await WithTimeout(composer.SendCommand.ExecuteAsync(null), "envoi");
        var sent = mail.Sent.SingleOrDefault() ?? throw new InvalidOperationException("Vérification en échec : aucun mail envoyé");
        Check(sent.To.Mailboxes.Single().Address == "destinataire@example.org" && sent.Attachments.Count() == 1, "mail envoyé incomplet");
        Check(!composer.IsOpen && drafts.Load(draftId) is null && mail.DeletedDrafts.Count >= 1, "brouillon non effacé après l'envoi");
        Check(composer.ShowSent, "bandeau « Mail envoyé » absent");
        await Task.Delay(600);
        await CaptureAsync(hwnd, directory, "15-envoye.png", report);
        composer.ShowSent = false;
        report.Add("Nouveau message : brouillon enregistré (local et Brouillons), destinataire invalide refusé, envoyé par le bouton Envoyer, brouillon effacé");

        // Carnet d'adresses : le destinataire est retenu, puis proposé dès les premières lettres.
        var contacts = services.GetRequiredService<ContactsViewModel>();
        Check(contacts.Items.Any(c => c.Address == "destinataire@example.org"), "destinataire non retenu dans le carnet d'adresses");
        var proposed = composer.SuggestRecipients("lea@example.org, dest");
        Check(proposed.Count > 0 && proposed[0].Result == "lea@example.org, Destinataire <destinataire@example.org>, ", $"destinataire proposé : {proposed.FirstOrDefault()}");
        report.Add("Carnet d'adresses : destinataire retenu, puis proposé pendant la frappe");

        // Serveur injoignable : le message attend dans la boîte d'envoi, puis part dès qu'il répond.
        mail.Offline = true;
        Check(await WithTimeout(composer.NewAsync(account.Id), "message hors connexion"), "nouveau message non ouvert");
        composer.To = "destinataire@example.org";
        composer.Subject = "Écrit sans connexion";
        composer.Body = "Bonjour";
        await WithTimeout(composer.SendCommand.ExecuteAsync(null), "envoi hors connexion");
        Check(!composer.IsOpen && window.Outbox is { HasItems: true, Items.Count: 1 } && !window.Drafts.HasDrafts && mail.Sent.Count == 1, "message non gardé dans la boîte d'envoi");
        await Task.Delay(600);
        await CaptureAsync(hwnd, directory, "15-boite-d-envoi.png", report);
        mail.Offline = false;
        await WithTimeout(window.Outbox.SendNowAsync(window.Outbox.Items[0]), "envoi depuis la boîte d'envoi");
        Check(!window.Outbox.HasItems && mail.Sent.Count == 2 && mail.Sent[1].Subject == "Écrit sans connexion", "message de la boîte d'envoi non parti");
        composer.ShowSent = false;
        report.Add("Boîte d'envoi : message gardé sans connexion, parti dès que le serveur répond");

        // Annulation d'envoi : le message attend quelques secondes ; « Annuler » le rend, sinon il part tout seul.
        var appSettings = services.GetRequiredService<ISettingsService>();
        appSettings.Update(s => s.UndoSendSeconds = 5);
        Check(await WithTimeout(composer.NewAsync(account.Id), "message annulable"), "nouveau message non ouvert");
        composer.To = "destinataire@example.org";
        composer.Subject = "Envoi annulé puis refait";
        composer.Body = "Bonjour";
        await WithTimeout(composer.SendCommand.ExecuteAsync(null), "envoi annulable");
        Check(!composer.IsOpen && window.Outbox.CanUndo && !window.Outbox.HasItems && mail.Sent.Count == 2, "envoi annulable : message déjà parti, ou sans bandeau");
        await Task.Delay(600);
        await CaptureAsync(hwnd, directory, "15-annuler-l-envoi.png", report);
        await WithTimeout(window.Outbox.UndoCommand.ExecuteAsync(null), "annuler l'envoi");
        Check(composer is { IsOpen: true, Subject: "Envoi annulé puis refait" } && composer.Draft!.Body == "Bonjour" && !window.Outbox.CanUndo && mail.Sent.Count == 2, "« Annuler » n'a pas rendu le message");
        await WithTimeout(composer.SendCommand.ExecuteAsync(null), "envoi refait");
        await WaitForAsync(() => mail.Sent.Count == 3 && !window.Outbox.CanUndo, "message parti après le délai");
        appSettings.Update(s => s.UndoSendSeconds = 0);
        composer.ShowSent = false;
        report.Add("Annulation d'envoi : « Annuler » rend le message, sinon il part après le délai");

        // Envoi programmé : le message attend dans la boîte d'envoi, repris puis jeté (rien ne part).
        var already = mail.Sent.Count;
        await composer.NewAsync(account.Id);
        (composer.To, composer.Subject, composer.Body) = ("destinataire@example.org", "Pour demain", "Bonjour");
        Check(await WithTimeout(composer.SendLaterAsync(DateTimeOffset.Now.AddDays(2)), "envoi programmé"), $"message non programmé : {composer.ErrorMessage}");
        Check(window.Outbox is { HasItems: true, Items.Count: 1 } && !composer.IsOpen && mail.Sent.Count == already, "message programmé absent de la boîte d'envoi, ou déjà parti");
        await Task.Delay(500);
        await CaptureAsync(hwnd, directory, "15-envoi-programme.png", report);
        Check(await WithTimeout(window.Outbox.EditAsync(window.Outbox.Items[0]), "message programmé repris") && composer.Subject == "Pour demain" && !window.Outbox.HasItems, "message programmé non repris");
        await DiscardAsync(composer, dialogs);
        composer.SentMessage = null;
        report.Add("Envoi programmé : attend dans la boîte d'envoi, repris sans partir");

        // Mise en forme, dans la vraie zone de saisie : gras, puces et image, gardés dans le brouillon puis envoyés.
        await composer.NewAsync(account.Id);
        (composer.To, composer.Subject) = ("destinataire@example.org", "Mise en forme");
        composer.Body = "Bonjour à tous\nPremier point\nDernier point\nFin";
        await Task.Delay(600);
        var pane = window.ComposerView;
        pane.Select(0, 7);
        pane.ToggleBold();
        pane.Select(15, 40);
        pane.ToggleList(Core.Compose.RichList.Bullet);
        pane.Select(46, 46);
        await WithTimeout(pane.InsertImageAsync(Path.Combine(AppContext.BaseDirectory, "Assets", "AppIcon.png")), "image placée dans le texte");
        await Task.Delay(1000);
        await CaptureAsync(hwnd, directory, "14-mise-en-forme.png", report);

        // L'image est dessinée, et pas seulement sa place réservée : des pixels de couleur dans la zone de saisie (son bord
        // accentué mis à part ; le reste est du texte noir sur blanc).
        var box = Find(pane, (RichEditBox _) => true)!;
        async Task<int> ColoredPixelsAsync()
        {
            var bitmap = new Microsoft.UI.Xaml.Media.Imaging.RenderTargetBitmap();
            await bitmap.RenderAsync(box);
            var pixels = (await bitmap.GetPixelsAsync()).ToArray();
            var count = 0;
            for (var y = 6; y < bitmap.PixelHeight - 6; y++)
            {
                for (var x = 6; x < bitmap.PixelWidth - 6; x++)
                {
                    var colors = pixels.AsSpan(((y * bitmap.PixelWidth) + x) * 4, 3);
                    count += Math.Max(colors[0], Math.Max(colors[1], colors[2])) - Math.Min(colors[0], Math.Min(colors[1], colors[2])) > 60 ? 1 : 0;
                }
            }

            return count;
        }

        var colored = await ColoredPixelsAsync();
        Check(colored > 1500, $"image réservée mais pas dessinée dans le texte ({colored} pixels de couleur)");

        // En cas d'échec, ce que Windows dit du texte : caractères, objets et leur texte de remplacement.
        string Typed()
        {
            var document = box.Document;
            document.GetText(Microsoft.UI.Text.TextGetOptions.None, out var text);
            return string.Concat(text.Select((c, i) =>
            {
                document.GetRange(i, i + 1).GetText(Microsoft.UI.Text.TextGetOptions.UseObjectText, out var name);
                return c is >= ' ' and < '\uFFF0' ? c.ToString() : $"[{(int)c:X4} « {name.Trim()} »]";
            }));
        }

        // Les actions restent en haut du volet, même étroit, avec l'état du brouillon à côté d'elles.
        var sendTop = Find(pane, (Button b) => b.Name == "SendButton")!.TransformToVisual(pane).TransformPoint(default).Y;
        Check(sendTop < 60, $"rédaction repoussée vers le bas : bouton Envoyer à {sendTop:0} pixels du haut");

        var typedHtml = composer.Draft!.BodyHtml ?? "(texte brut)";
        Check(typedHtml.StartsWith("<div><b>Bonjour</b> à tous</div>\n<ul>\n<li>Premier point</li>\n<li>Dernier point</li>\n</ul>\n<div>Fin<img src=\"cid:", StringComparison.Ordinal), $"mise en forme : {typedHtml.ReplaceLineEndings(" ")} ; zone de saisie : {Typed()}");
        composer.SaveLocal();
        var formattedId = composer.Draft.Id;
        shell.CurrentDraft = null;
        await Task.Delay(400);
        Check(await WithTimeout(composer.ResumeAsync(formattedId), "brouillon mis en forme repris"), "brouillon mis en forme non repris");
        await Task.Delay(800);
        await CaptureAsync(hwnd, directory, "14-mise-en-forme-reprise.png", report);
        colored = await ColoredPixelsAsync();
        Check(colored > 1500, $"image non dessinée dans le brouillon repris ({colored} pixels de couleur)");
        Check(composer.Draft!.BodyHtml == typedHtml && drafts.Load(formattedId)?.BodyHtml == typedHtml, $"mise en forme changée par la reprise : {composer.Draft.BodyHtml?.ReplaceLineEndings(" ")} ; zone de saisie : {Typed()}");
        await WithTimeout(composer.SendCommand.ExecuteAsync(null), "message mis en forme envoyé");
        Check(mail.Sent[^1].HtmlBody?.Contains("<b>Bonjour</b>", StringComparison.Ordinal) == true && mail.Sent[^1].TextBody!.Contains("• Premier point", StringComparison.Ordinal), "version HTML ou texte absente");
        composer.SentMessage = null;
        report.Add("Mise en forme : gras, puces et image, gardés dans le brouillon et envoyés en HTML et en texte");

        // Brouillon gardé : il apparaît dans « Brouillons gardés », et se reprend de là.
        Check(await WithTimeout(composer.NewAsync(account.Id), "message à garder"), "nouveau message non ouvert");
        composer.Subject = "À finir plus tard";
        composer.Body = "Début du message.";
        var closing = composer.CloseCommand.ExecuteAsync(null);
        await WaitForAsync(() => dialogs.Current is not null, "« Garder ce brouillon ? » (à garder)");
        dialogs.Choose(ContentDialogResult.Primary);
        await WithTimeout(closing, "brouillon gardé");
        Check(!composer.IsOpen && window.Drafts is { HasDrafts: true, Items.Count: 1 } && window.Drafts.Items[0].Subject == "À finir plus tard", "brouillon gardé absent de la liste");
        await Task.Delay(600);
        await CaptureAsync(hwnd, directory, "15-brouillons-gardes.png", report);
        Check(await WithTimeout(window.Drafts.ResumeAsync(window.Drafts.Items[0]), "brouillon repris"), "brouillon gardé non repris");
        Check(composer is { IsOpen: true, Subject: "À finir plus tard", Body: "Début du message." } && !window.Drafts.HasDrafts, "brouillon repris incomplet, ou encore dans la liste");
        await DiscardAsync(composer, dialogs);
        report.Add("Brouillons gardés : listés dans le volet de gauche, repris tels quels");
    }

    /// <summary>
    /// Confort : recherche (cache puis serveur), mail reçu en direct et clic sur sa notification, corbeille, suppression
    /// définitive seulement après confirmation (refusée ici), déplacement, boîte de réception unifiée avec un deuxième
    /// compte, lien mailto: (brouillon prérempli, rien n'est envoyé).
    /// </summary>
    private static async Task ComfortAsync(MainWindow window, IServiceProvider services, DialogService dialogs, Account account, IntPtr hwnd, string directory, List<string> report)
    {
        var mailbox = window.Mailbox;
        var messages = window.Messages;
        var mail = (SmokeMailService)services.GetRequiredService<IMailService>();
        var inbox = mailbox.Items.First(i => i.AccountId == account.Id && i.Role == FolderRole.Inbox);
        mailbox.SelectedItem = inbox;
        await WaitForAsync(() => !messages.IsLoading && messages.Messages.Count > 0 && messages.FolderName == "INBOX", "boîte de réception");

        // Recherche plein texte dans le cache (sans accents ni casse), puis sur le serveur.
        await WithTimeout(messages.SearchAsync("FACTURE novembre"), "recherche");
        Check(messages.IsSearching && messages.Messages.Any(m => m.Uid == SmokeMailService.TrappedUid), $"recherche : {messages.Messages.Count} résultat(s)");
        await Task.Delay(600);
        await CaptureAsync(hwnd, directory, "16-recherche.png", report);
        await WithTimeout(messages.SearchServerCommand.ExecuteAsync(null), "recherche sur le serveur");
        await WithTimeout(messages.EndSearchAsync(), "fin de la recherche");
        await WaitForAsync(() => !messages.IsLoading && !messages.IsSearching && messages.FolderName == "INBOX", "retour au dossier");

        // Filtres seuls (sans texte) : expéditeur et pièce jointe.
        messages.SearchFrom = "Service";
        messages.SearchAttachments = true;
        await WithTimeout(window.SearchWithFiltersAsync(), "recherche avec des filtres");
        Check(messages.IsSearching && messages.Messages.Count > 0 && messages.Messages.All(m => m.Header.HasAttachments && m.Sender == "Service client"), $"filtres de recherche : {messages.Messages.Count} résultat(s)");
        await Task.Delay(600);
        await CaptureAsync(hwnd, directory, "16-recherche-filtres.png", report);
        await WithTimeout(messages.ClearSearchFiltersAsync(), "filtres effacés");
        await WaitForAsync(() => !messages.IsLoading && !messages.IsSearching && messages.FolderName == "INBOX", "retour au dossier après les filtres");
        report.Add("Recherche : trouvée dans le cache (FTS5, sans accents ni casse), puis sur le serveur ; filtres expéditeur et pièce jointe");

        // Réception en direct (simulée) : le mail arrive en tête, le compteur suit ; clic sur sa notification.
        var watcher = (SmokeMailWatcher)services.GetRequiredService<IMailWatcher>();
        Check(watcher.Watched.Any(a => a.Id == account.Id), "le compte n'est pas surveillé (réception en direct)");
        var unread = inbox.Unread;
        var fresh = new MessageHeader(500, "Arrivé en direct", "Léa Dubois", "lea@example.org", DateTimeOffset.Now, false, false, 1000);
        watcher.Deliver(account, [fresh]);
        await WaitForAsync(() => messages.Messages.Count > 0 && messages.Messages[0].Uid == 500, "mail reçu en direct en tête de liste");
        Check(inbox.Unread == unread + 1, $"compteur après un mail reçu : {inbox.Unread}");

        // Pastille de la barre des tâches : suit les non lus, se coupe et revient avec le réglage.
        var badge = services.GetRequiredService<TaskbarBadge>();
        var expected = UnreadBadge.Text(mailbox.InboxUnread);
        Check(mailbox.InboxUnread > 0 && expected is not null, $"aucun non lu pour la pastille ({mailbox.InboxUnread})");
        await WaitForAsync(() => badge.LastText == expected, $"pastille « {expected} » ({mailbox.InboxUnread} non lus)");
        Check(!badge.TaskbarAvailable || (badge.LastResult >= 0 && badge.LastIconSize >= 16), $"pastille refusée (0x{badge.LastResult:X8}, {badge.LastIconSize} px)");
        var appSettings = services.GetRequiredService<ISettingsService>();
        appSettings.Update(s => s.ShowUnreadBadge = false);
        await WaitForAsync(() => badge.LastText is null, "pastille retirée (réglage coupé)");
        appSettings.Update(s => s.ShowUnreadBadge = true);
        await WaitForAsync(() => badge.LastText == expected, "pastille revenue (réglage remis)");
        report.Add($"Pastille des non lus : « {expected} » sur l'icône de la barre des tâches ({(badge.TaskbarAvailable ? $"{badge.LastIconSize} px" : "barre des tâches absente")}), retirée puis remise par le réglage");
        mailbox.SelectedItem = mailbox.Items.First(i => i.Folder?.FullName == "Envoyés");
        var notifier = (SmokeNotifier)services.GetRequiredService<INotifier>();
        notifier.Click(new NotificationActivation(account.Id, [119, 118]));
        await WaitForAsync(() => mailbox.SelectedItem == inbox && !messages.IsLoading, "clic sur une notification de plusieurs mails : boîte de réception");

        // Un seul mail annoncé : il s'ouvre, depuis un autre dossier ; « Répondre » prépare la réponse ; « Marquer comme lu ».
        mailbox.SelectedItem = mailbox.Items.First(i => i.Folder?.FullName == "Envoyés");
        await WaitForAsync(() => !messages.IsLoading && messages.FolderName == "Envoyés", "autre dossier");
        notifier.Click(new NotificationActivation(account.Id, [116]));
        await WaitForAsync(() => mailbox.Reader.Content?.Uid == 116 && mailbox.SelectedItem == inbox, "clic sur une notification : le mail s'ouvre");
        notifier.Click(new NotificationActivation(account.Id, [115], NotificationAction.Reply));
        await WaitForAsync(() => window.Composer is { IsOpen: true } && window.Composer.Subject == "Re: Réunion de jeudi", "« Répondre » sur une notification");

        // Envoyée : le mail d'origine est marqué « répondu », sur le serveur et dans la liste.
        await WithTimeout(window.Composer.SendCommand.ExecuteAsync(null), "réponse envoyée");
        Check(mail.Answered.SequenceEqual([(115u, false)]) && messages.Messages.First(m => m.Uid == 115).IsAnswered, "mail d'origine non marqué « répondu »");
        report.Add("Réponse envoyée : mail d'origine marqué « répondu »");
        notifier.Click(new NotificationActivation(account.Id, [114], NotificationAction.MarkRead));
        await WaitForAsync(() => messages.Messages.First(m => m.Uid == 114).IsRead, "« Marquer comme lu » sur une notification");
        Check(mailbox.Reader.Uid == 115, "« Marquer comme lu » a changé le mail ouvert");
        report.Add("Réception en direct : mail ajouté en tête, compteur mis à jour ; notification : ouvre le bon mail, répond, marque lu");

        // Supprimer : vers la corbeille, sans question.
        var victim = messages.Messages.First(m => m.Uid != SmokeMailService.TrappedUid);
        Check(await WithTimeout(mailbox.DeleteAsync(victim), "suppression"), "mail non supprimé");
        Check(mail.Moves.Contains((victim.Uid, "INBOX", "Corbeille")) && !messages.Messages.Contains(victim) && dialogs.Current is null, "mail non mis à la corbeille");

        // Depuis la corbeille : suppression définitive seulement après confirmation (refusée ici).
        var trashed = new MessageItemViewModel(account.Id, "Corbeille", victim.Header, "(sans objet)", DateTimeOffset.Now);
        var forever = mailbox.DeleteAsync(trashed);
        await WaitForAsync(() => dialogs.Current is not null, "confirmation de la suppression définitive");
        await Task.Delay(500);
        await CaptureAsync(hwnd, directory, "17-supprimer-definitivement.png", report);
        dialogs.Choose(ContentDialogResult.None);
        Check(!await WithTimeout(forever, "suppression définitive refusée") && mail.PermanentlyDeleted.Count == 0, "suppression définitive sans accord");

        // Déplacer vers un autre dossier du compte.
        var moved = messages.Messages.First(m => m.Uid != SmokeMailService.TrappedUid);
        var target = mailbox.MoveTargets(moved).First(t => t.Folder?.FullName == "Archives/2026");
        Check(await WithTimeout(mailbox.MoveAsync(moved, target), "déplacement"), "mail non déplacé");
        Check(mail.Moves.Contains((moved.Uid, "INBOX", "Archives/2026")), "déplacement non demandé au serveur");
        report.Add("Supprimer : corbeille d'abord ; définitif seulement après confirmation (refusée) ; déplacer : OK");

        // Déplacé par erreur : « Annuler » le remet dans son dossier.
        var archived = messages.Messages[0];
        Check(await WithTimeout(mailbox.MoveAsync(archived, mailbox.Items.First(i => i.Folder?.FullName == "Archives/2026")), "déplacement") && mailbox.CanUndoMove, "déplacement non annulable");
        await Task.Delay(400);
        await CaptureAsync(hwnd, directory, "17-annuler-deplacement.png", report);
        await WithTimeout(mailbox.UndoMoveAsync(), "déplacement annulé");
        Check(mail.Batches[^1] == "back Archives/2026 1" && !mailbox.CanUndoMove && messages.Messages.Any(m => m.Uid == archived.Uid), "mail non remis dans son dossier");
        report.Add("Déplacement : annulé, le mail revient dans son dossier");

        // Dossiers : créé, renommé puis supprimé (vide), le volet suit à chaque fois.
        async Task AnswerTextAsync(string text)
        {
            await WaitForAsync(() => dialogs.Current is { Content: TextBox }, "nom du dossier demandé");
            ((TextBox)dialogs.Current!.Content).Text = text;
            await Task.Delay(300);
            dialogs.Choose(ContentDialogResult.Primary);
        }

        var creating = mailbox.CreateFolderAsync(mailbox.Items.First(i => i.IsAccount));
        await AnswerTextAsync("Factures");
        Check(await WithTimeout(creating, "dossier créé") && mail.CreatedFolders.SequenceEqual(["Factures"]), "dossier non créé");
        var renaming = mailbox.RenameFolderAsync(mailbox.Items.First(i => i.Folder?.FullName == "Factures"));
        await AnswerTextAsync("Factures payées");
        Check(await WithTimeout(renaming, "dossier renommé"), "dossier non renommé");
        await Task.Delay(300);
        await CaptureAsync(hwnd, directory, "17-dossier-cree.png", report);
        var deletingFolder = mailbox.DeleteFolderAsync(mailbox.Items.First(i => i.Folder?.FullName == "Factures payées"));
        await WaitForAsync(() => dialogs.Current is not null, "suppression du dossier confirmée");
        dialogs.Choose(ContentDialogResult.Primary);
        Check(await WithTimeout(deletingFolder, "dossier supprimé") && mailbox.Items.All(i => i.Folder?.FullName != "Factures payées"), "dossier non supprimé");
        mail.CreatedFolders.Clear();
        report.Add("Dossiers : créé, renommé, supprimé après confirmation");

        // Le volet vient d'être reconstruit : la ligne affichée de la boîte de réception est une autre.
        inbox = mailbox.Items.First(i => i.AccountId == account.Id && i.Role == FolderRole.Inbox);
        Check(mailbox.SelectedItem == inbox, "boîte de réception plus choisie après un changement de dossiers");

        // Archiver sans dossier Archives sur le serveur : sa création est proposée ; refusée, rien ne bouge.
        var archiving = mailbox.ArchiveAsync([messages.Messages[0]]);
        await WaitForAsync(() => dialogs.Current is not null, "création du dossier Archives proposée");
        await Task.Delay(500);
        await CaptureAsync(hwnd, directory, "17-archiver.png", report);
        dialogs.Choose(ContentDialogResult.None);
        Check(await WithTimeout(archiving, "archivage refusé") == 0 && mail.CreatedFolders.Count == 0, "dossier créé sans accord");
        report.Add("Archiver : dossier manquant proposé, jamais créé sans accord");

        // Ctrl+A dans la vraie liste : tout est choisi et rien de neuf ne s'ouvre (donc rien n'est marqué lu) ; le clic
        // droit vise toute la sélection : « Marquer comme lu » en une commande, puis non lu pour ceux qui l'étaient.
        var reader = mailbox.Reader;
        uint? ShownUid() => reader.HasMessage ? reader.Uid : null;
        var shownUid = ShownUid();
        var flags = mail.FlagChanges.Count;
        window.SelectAllMessages();
        await WaitForAsync(() => messages.SelectedMessages.Count == messages.Messages.Count, "Ctrl+A : tous les mails choisis");
        Check(ShownUid() == shownUid && mail.FlagChanges.Count == flags, "Ctrl+A a ouvert (et marqué lu) un mail");
        var all = messages.TargetsOf(messages.Messages[^1]);
        Check(all.Count == messages.Messages.Count, $"clic droit sur la sélection : {all.Count} mail(s) visé(s) sur {messages.Messages.Count}");
        var wereUnread = all.Where(m => !m.IsRead).ToList();
        Check(wereUnread.Count > 0, "aucun mail non lu pour essayer « Marquer comme lu »");
        var inboxUnread = inbox.Unread;
        await Task.Delay(500);
        await CaptureAsync(hwnd, directory, "17-tout-selectionner.png", report);
        await WithTimeout(window.SetReadAsync(all, read: true), "sélection marquée lue");
        Check(messages.Messages.All(m => m.IsRead) && mail.Batches[^1] == $"flags INBOX {wereUnread.Count}", $"sélection non marquée lue en une commande ({mail.Batches[^1]})");
        Check(inbox.Unread == Math.Max(0, inboxUnread - wereUnread.Count), $"compteur après « Marquer comme lu » : {inbox.Unread}");
        await WithTimeout(window.SetReadAsync(wereUnread, read: false), "mails remis non lus");
        Check(wereUnread.All(m => !m.IsRead), "mails non remis non lus");

        // Maj + clic sur trois mails, puis Suppr : les trois à la corbeille en une commande, sans question, et aucun
        // ne reste choisi ni ouvert.
        window.SelectMessageRange(messages.Messages.Count - 4, 3);
        await WaitForAsync(() => messages.SelectedMessages.Count == 3, "Maj + clic : trois mails choisis");
        var three = messages.SelectedMessages.ToList();
        await WithTimeout(window.DeleteAsync(messages.SelectedMessages), "suppression de la sélection");
        Check(
            three.All(m => !messages.Messages.Contains(m) && mail.Moves.Contains((m.Uid, "INBOX", "Corbeille"))) && mail.Batches[^1] == "trash INBOX 3" && dialogs.Current is null,
            $"sélection non mise à la corbeille en une commande ({mail.Batches[^1]})");
        Check(messages.SelectedMessages.Count == 0 && !three.Any(m => ShownUid() == m.Uid), "un mail supprimé est resté choisi ou ouvert");
        report.Add("Sélection : Ctrl+A choisit tout sans rien ouvrir ; lu / non lu et corbeille en une commande par dossier");

        // Filtre de la liste par son vrai menu : « Non lus », puis « Lus » (recherchés sur le serveur), puis « Tous ».
        Check(window.IsReadFilterShown, "bouton de filtre lu / non lu absent");
        window.ChooseReadFilter(1);
        await WaitForAsync(() => messages.Filter == ReadFilter.Unread && !messages.IsLoading, "filtre « Non lus »");
        Check(messages.Messages.Count > 0 && messages.Messages.All(m => !m.IsRead), "filtre « Non lus » : liste vide ou mail lu affiché");
        await Task.Delay(500);
        await CaptureAsync(hwnd, directory, "25-filtre-non-lus.png", report);
        window.ChooseReadFilter(2);
        await WaitForAsync(() => messages.Filter == ReadFilter.Read && !messages.IsLoading, "filtre « Lus »");
        Check(messages.Messages.Count > 0 && messages.Messages.All(m => m.IsRead), "filtre « Lus » : liste vide ou mail non lu affiché");
        window.ChooseReadFilter(3);
        await WaitForAsync(() => messages.Filter == ReadFilter.Flagged && !messages.IsLoading, "filtre « Avec étoile »");
        Check(messages.Messages.Count > 0 && messages.Messages.All(m => m.IsFlagged), "filtre « Avec étoile » : liste vide ou mail sans étoile affiché");
        window.ChooseReadFilter(0);
        await WaitForAsync(() => messages.Filter == ReadFilter.All && !messages.IsLoading, "filtre retiré");

        // Étoile de la liste, par son vrai bouton : posée sans ouvrir le mail.
        var starred = messages.Messages.First(m => !m.IsFlagged && m.Uid != reader.Uid);
        var openUid = ShownUid();
        await ClickAsync(window.Content, (Button b) => ReferenceEquals(b.Tag, starred), "étoile d'un mail de la liste");
        await WaitForAsync(() => starred.IsFlagged, "étoile posée depuis la liste");
        Check(mail.FlagChanges.Contains((starred.Uid, null, true)) && ShownUid() == openUid, "étoile non demandée au serveur, ou mail ouvert par le clic");
        report.Add("Étoile : posée depuis la liste sans ouvrir le mail, filtre « Avec étoile »");
        Check(messages.Messages.Any(m => m.IsRead) && messages.Messages.Any(m => !m.IsRead), "« Tous » ne remontre pas lus et non lus");
        report.Add("Filtre : « Non lus » et « Lus » cherchés sur le serveur par le vrai menu, puis retour à « Tous »");

        // Tri par expéditeur, par le vrai menu (après les quatre filtres et le séparateur), puis retour à l'ordre habituel.
        window.ChooseReadFilter(7);
        await WaitForAsync(() => messages.Sort == MessageSort.Sender && !messages.IsLoading && messages.Messages.Count > MessageListViewModel.PageSize, "tri par expéditeur");
        var names = messages.Messages.Select(m => m.Sender).Distinct().ToList();
        Check(names.Count > 1 && names.SequenceEqual(names.Order(StringComparer.CurrentCultureIgnoreCase)), $"tri par expéditeur : {string.Join(", ", names)}");
        await Task.Delay(400);
        await CaptureAsync(hwnd, directory, "25-tri-expediteur.png", report);
        window.ChooseReadFilter(5);
        await WaitForAsync(() => messages.Sort == MessageSort.Newest && !messages.IsLoading && messages.Messages.Count == MessageListViewModel.PageSize, "retour au tri par date");
        report.Add("Tri : par expéditeur puis par date, par le vrai menu");

        // Conversations : trois mails sur une ligne, dépliés d'un clic, puis groupement coupé.
        var ungrouped = messages.Messages.Count;
        messages.IsGrouped = true;
        Check(messages.Rows.Count == ungrouped - 2 && messages.Messages.Count == ungrouped, $"conversations : {messages.Rows.Count} lignes pour {ungrouped} mails");
        var conversation = messages.Rows.Single(m => m.ConversationCount == 3);
        messages.ToggleConversation(conversation);
        await Task.Delay(600);
        await CaptureAsync(hwnd, directory, "25-conversations.png", report);
        Check(messages.Rows.Count == ungrouped && messages.Rows.Count(m => m.IsInConversation) == 2, "conversation non dépliée");
        messages.IsGrouped = false;
        await Task.Delay(300);
        report.Add("Conversations : groupées, dépliées, puis liste ordinaire");

        // Boîte de réception unifiée : un deuxième compte (même serveur de test).
        var accounts = services.GetRequiredService<AccountStore>();
        var credentials = services.GetRequiredService<ICredentialStore>();
        var second = account with { Id = Guid.NewGuid().ToString("N"), Address = "dominique@example.org", DisplayName = "Dominique", UserName = "dominique@example.org" };
        credentials.SetPassword(second.Id, SmokeMailService.Password);
        accounts.Save(second);
        await WithTimeout(mailbox.RefreshAsync(), "deuxième compte");
        var unified = mailbox.Items.FirstOrDefault(i => i.IsUnified) ?? throw new InvalidOperationException("Vérification en échec : boîte de réception unifiée absente");
        mailbox.SelectedItem = unified;
        await WaitForAsync(() => !messages.IsLoading && messages.IsUnified && messages.Messages.Select(m => m.AccountId).Distinct().Count() == 2, "boîte de réception unifiée");
        await Task.Delay(800);
        await CaptureAsync(hwnd, directory, "18-boites-unifiees.png", report);

        // Replier un compte : ses dossiers quittent le volet, le dossier affiché reste affiché (sans surbrillance) et le
        // choix est gardé dans les réglages ; déplié, ses dossiers reviennent et la surbrillance aussi.
        var settings = services.GetRequiredService<ISettingsService>();
        var sentFolder = mailbox.Items.First(i => i.AccountId == account.Id && i.Folder?.FullName == "Envoyés");
        mailbox.SelectedItem = sentFolder;
        await WaitForAsync(() => !messages.IsLoading && messages.FolderName == "Envoyés" && window.NavSelection == sentFolder, "dossier Envoyés en surbrillance");
        window.SetAccountExpanded(account.Id, false);
        await WaitForAsync(() => window.NavSelection is null, "surbrillance retirée du dossier masqué");
        Check(!mailbox.Items.Any(i => i.AccountId == account.Id && !i.IsAccount) && mailbox.Items.Any(i => i.AccountId == second.Id && !i.IsAccount), "compte replié : ses dossiers seuls doivent quitter le volet");
        Check(mailbox.SelectedItem == sentFolder && messages.FolderName == "Envoyés", "compte replié : le dossier affiché doit rester affiché");
        Check(settings.Current.CollapsedAccounts.Contains(account.Id), "compte replié non gardé dans les réglages");
        await Task.Delay(500);
        await CaptureAsync(hwnd, directory, "18-compte-replie.png", report);
        window.SetAccountExpanded(account.Id, true);
        await WaitForAsync(() => window.NavSelection == sentFolder, "surbrillance rendue au dossier affiché");
        Check(settings.Current.CollapsedAccounts.Length == 0, "compte déplié encore noté replié");
        report.Add("Volet : un compte se replie et se déplie (dossier affiché gardé), choix gardé dans les réglages");

        // Bouton « menu » : le volet se réduit en rail d'icônes (boîte unifiée et comptes, sans dossiers), le choix est
        // gardé dans les réglages, et le dossier affiché ne change pas.
        var paneWidth = window.NavPaneWidth;
        Check(paneWidth > 200 && !settings.Current.NavPaneCompact, $"volet de départ déployé attendu ({paneWidth})");
        mailbox.TogglePaneCommand.Execute(null);
        await WaitForAsync(() => window.NavPaneWidth is > 0 and < 100, "volet réduit en rail d'icônes");
        Check(settings.Current.NavPaneCompact, "volet réduit non gardé dans les réglages");
        Check(mailbox.RailItems.Count == 3 && mailbox.RailItems[0].IsUnified, $"rail : boîte unifiée et deux comptes attendus ({mailbox.RailItems.Count})");
        Check(mailbox.SelectedItem == sentFolder && mailbox.SelectedRailItem?.AccountId == account.Id, "rail : le compte du dossier affiché doit être en surbrillance");
        await Task.Delay(500);
        await CaptureAsync(hwnd, directory, "18-volet-reduit.png", report);
        mailbox.TogglePaneCommand.Execute(null);
        await WaitForAsync(() => window.NavPaneWidth > 200, "volet redéployé");
        Check(!settings.Current.NavPaneCompact && mailbox.SelectedItem == sentFolder, "volet redéployé : choix non gardé ou dossier changé");
        report.Add("Volet : bouton « menu » réduit le volet en rail d'icônes et le redéploie, choix gardé dans les réglages");

        // Séparateurs : largeurs changées, gardées dans les réglages, puis remises.
        window.ResizePanes(220, 380, save: true);
        await WaitForAsync(() => Math.Abs(window.NavPaneWidth - 220) < 2 && Math.Abs(window.ListPaneWidth - 380) < 2, $"volets redimensionnés ({window.NavPaneWidth}, {window.ListPaneWidth})");
        Check(settings.Current is { NavPaneWidth: 220, ListPaneWidth: 380 }, "largeurs des volets non gardées dans les réglages");
        await Task.Delay(500);
        await CaptureAsync(hwnd, directory, "18-volets-redimensionnes.png", report);
        window.ResizePanes(Core.Models.PaneWidths.DefaultNav, Core.Models.PaneWidths.DefaultList, save: true);
        report.Add("Volets : largeurs réglées par les séparateurs, gardées dans les réglages");

        // Sauvegarde des réglages : un fichier avec les comptes, sans aucun mot de passe ; restaurée, elle ne double rien.
        var backup = services.GetRequiredService<BackupViewModel>();
        var known = accounts.All.Count;
        await WithTimeout(backup.SaveAsync(), "réglages sauvegardés");
        var saved = Directory.GetFiles(directory, "Quai Mail *.json").Single();
        var backupText = File.ReadAllText(saved);
        Check(!backup.HasFailed && backupText.Contains(second.Address, StringComparison.Ordinal) && !backupText.Contains(SmokeMailService.Password, StringComparison.Ordinal), $"sauvegarde des réglages : {backup.Status}");
        services.GetRequiredService<FileDialogs>().SmokeBackup = saved;
        await WithTimeout(backup.RestoreAsync(), "réglages restaurés");
        Check(!backup.HasFailed && accounts.All.Count == known, $"restauration des réglages : {backup.Status}, {accounts.All.Count} compte(s)");
        await Task.Delay(500);
        report.Add("Sauvegarde des réglages : fichier sans mot de passe, restauré sans rien doubler");

        var removing = mailbox.RemoveAccountAsync(second.Id);
        await WaitForAsync(() => dialogs.Current is not null, "retrait du deuxième compte");
        dialogs.Choose(ContentDialogResult.Primary);
        Check(await WithTimeout(removing, "retrait du deuxième compte"), "deuxième compte non retiré");
        report.Add("Boîte de réception unifiée : deux comptes mêlés par date");

        // Lien mailto: : brouillon prérempli, rien n'est envoyé.
        var composer = window.Composer;
        var sent = mail.Sent.Count;
        Check(Core.Compose.MailtoLink.TryParse("mailto:lea@example.org?subject=Depuis%20un%20lien&body=Bonjour", out var link), "lien mailto illisible");
        Check(await WithTimeout(composer.NewFromLinkAsync(link, account.Id), "lien mailto"), "lien mailto non ouvert");
        Check(composer is { IsOpen: true, To: "lea@example.org", Subject: "Depuis un lien" } && composer.Draft!.Body.StartsWith("Bonjour\n\n-- \n", StringComparison.Ordinal), "brouillon du lien mailto");
        await DiscardAsync(composer, dialogs);

        // Le même lien cliqué dans un mail : la rédaction de Quai Mail, pas une autre messagerie.
        var launcher = (SmokeLauncher)services.GetRequiredService<ILauncher>();
        var before = launcher.Opened.Count;
        Check(await WithTimeout(reader.OpenLinkAsync(new Uri("mailto:hugo@example.org?subject=Depuis%20un%20mail")), "lien mailto dans un mail"), "lien mailto d'un mail non ouvert");
        Check(composer is { IsOpen: true, To: "hugo@example.org", Subject: "Depuis un mail" } && launcher.Opened.Count == before, "lien mailto d'un mail ouvert ailleurs que dans la rédaction");
        await DiscardAsync(composer, dialogs);
        Check(mail.Sent.Count == sent, "un lien mailto ne doit rien envoyer");
        report.Add("Lien mailto (de Windows, ou dans un mail) : brouillon prérempli, rien envoyé");
    }

    /// <summary>
    /// Connexion par le navigateur (fournisseur simulé : le « navigateur » suit aussitôt le retour local, jetons en
    /// mémoire, aucune requête vers l'extérieur) : bouton « Se connecter avec Google » du formulaire, PKCE, jeton de
    /// renouvellement dans le coffre de Windows et nulle part ailleurs, « Se reconnecter », retrait du compte.
    /// </summary>
    private static async Task BrowserSignInAsync(MainWindow window, IServiceProvider services, DialogService dialogs, IntPtr hwnd, string directory, List<string> report)
    {
        var embedded = BrowserSignIn.Embedded;
        report.Add($"Inscription OAuth intégrée à cette compilation : Google {(embedded.For(AccountAuth.Google) is null ? "non" : "oui")}, Microsoft {(embedded.For(AccountAuth.Microsoft) is null ? "non" : "oui")}");

        var mailbox = window.Mailbox;
        var browser = services.GetRequiredService<SmokeBrowser>();
        var credentials = services.GetRequiredService<ICredentialStore>();
        var paths = services.GetRequiredService<AppPaths>();
        var adding = window.AddAccountAsync();
        await WaitForAsync(() => dialogs.Current is AccountDialog, "formulaire d'ajout de compte (navigateur)");
        var dialog = (AccountDialog)dialogs.Current!;
        var editor = dialog.Editor;
        if (!BrowserSignIn.Available)
        {
            // Pas encore proposée : boutons grisés « à venir », l'ajout par mot de passe reste la voie normale.
            Check(!editor.CanSignIn, "connexion par le navigateur proposée alors qu'elle est à venir");
            await WaitForAsync(() => dialog.IsLoaded && !dialog.SignInButtonsEnabled, "boutons de connexion par le navigateur grisés");
            Check(editor.GoogleSignInText == Loc.Get("AccountDialog_SignInGoogleSoon") && editor.MicrosoftSignInText == Loc.Get("AccountDialog_SignInMicrosoftSoon"), "mention « à venir » absente");
            editor.Address = "dominique@outlook.fr";
            await WithTimeout(editor.DetectAsync(), "détection Outlook.com");
            await Task.Delay(800);
            await CaptureAsync(hwnd, directory, "19-connexion-a-venir.png", report);
            dialogs.Current?.Hide();
            Check(await WithTimeout(adding, "fermeture du formulaire") is null && mailbox.HasNoAccount, "aucun compte ne doit être ajouté");
            Check(browser.Opened.Count == 0, "aucune page de connexion ne doit s'ouvrir");
            report.Add("Connexion Gmail / Outlook.com par le navigateur : boutons grisés « à venir »");
            return;
        }

        Check(editor is { CanSignInWithGoogle: true, CanSignInWithMicrosoft: true }, "boutons « Se connecter avec Google / Microsoft » absents");
        editor.Address = "dominique@gmail.com";
        await WithTimeout(editor.DetectAsync(), "détection Gmail");
        Check(editor.Hint?.Contains(Loc.Get("AccountDialog_SignInGoogle"), StringComparison.Ordinal) == true, $"conseil Gmail : « {editor.Hint} »");
        await Task.Delay(800);
        await CaptureAsync(hwnd, directory, "19-connexion-navigateur.png", report);

        dialog.ClickSignInWithGoogle();
        var account = await WithTimeout(adding, "connexion Google") ?? throw new InvalidOperationException($"Vérification en échec : compte Google non ajouté ({editor.ErrorMessage})");
        Check(account.Auth == AccountAuth.Google, "compte enregistré sans la connexion Google");
        var opened = browser.Opened.Single();
        var query = System.Web.HttpUtility.ParseQueryString(opened.Query);
        Check(
            opened.GetLeftPart(UriPartial.Path) == "https://accounts.google.com/o/oauth2/v2/auth" && query["code_challenge_method"] == "S256"
            && query["redirect_uri"]?.StartsWith("http://", StringComparison.Ordinal) == true && new Uri(query["redirect_uri"]!).IsLoopback,
            $"page de connexion : {opened.GetLeftPart(UriPartial.Path)}");
        Check(credentials.GetPassword(account.Id) == SmokeTokenEndpoint.RefreshToken, "jeton de renouvellement absent du coffre de Windows");
        var json = File.ReadAllText(paths.AccountsFile);
        Check(
            !json.Contains(SmokeTokenEndpoint.RefreshToken, StringComparison.Ordinal) && !json.Contains(SmokeMailService.AccessToken, StringComparison.Ordinal)
            && json.Contains("\"auth\": \"google\"", StringComparison.Ordinal),
            "accounts.json : jeton écrit ou connexion Google absente");
        await WaitForAsync(() => mailbox.Items.Any(i => i.IsAccount && i.AccountId == account.Id && i.UsesBrowserSignIn), "compte Google affiché");
        report.Add("Connexion par le navigateur : page officielle (PKCE), retour local, jeton de renouvellement dans le coffre de Windows seulement");

        Check(await WithTimeout(window.ReconnectAccountAsync(account.Id), "se reconnecter"), $"reconnexion refusée : {mailbox.ErrorMessage}");
        Check(browser.Opened.Count == 2 && System.Web.HttpUtility.ParseQueryString(browser.Opened[1].Query)["login_hint"] == "dominique@gmail.com", "« Se reconnecter » n'a pas rouvert la page de connexion");
        report.Add("Se reconnecter : nouvelle page de connexion pour le même compte");

        var removing = mailbox.RemoveAccountAsync(account.Id);
        await WaitForAsync(() => dialogs.Current is not null, "retrait du compte Google");
        dialogs.Choose(ContentDialogResult.Primary);
        Check(await WithTimeout(removing, "retrait du compte Google"), "compte Google non retiré");
        Check(credentials.GetPassword(account.Id) is null, "jeton de renouvellement resté dans le coffre après le retrait");
        report.Add("Retrait du compte Google : jeton de renouvellement effacé du coffre");
    }

    /// <summary>
    /// Mail signé reçu (dossier Archives/2026, signé par la clé d'un correspondant) : la signature n'est pas une pièce
    /// jointe ; recherche automatique coupée, bandeau « clé inconnue » et bouton, sans aucune requête ; « Chercher sur
    /// keys.openpgp.org » (faux serveur) : signature vérifiée ; rouvert : vérifiée avec la clé gardée, sans redemander.
    /// </summary>
    private static async Task SignedReceivedAsync(MainWindow window, IServiceProvider services, Account account, IntPtr hwnd, string directory, List<string> report)
    {
        var mailbox = window.Mailbox;
        var messages = window.Messages;
        var reader = mailbox.Reader;
        var keyServer = (SmokeKeyServer)services.GetRequiredService<Core.Pgp.IPgpKeyServer>();
        var settings = services.GetRequiredService<ISettingsService>();
        settings.Update(s => s.LookUpPgpKeys = false);
        mailbox.SelectedItem = mailbox.Items.First(i => i.AccountId == account.Id && i.Folder?.FullName == SmokeMailService.SignedFolder);
        await WaitForAsync(() => !messages.IsLoading && messages.FolderName == SmokeMailService.SignedFolder && messages.Messages.Count == 1, "dossier du mail signé");
        messages.SelectedMessage = messages.Messages[0];
        await WaitForAsync(() => reader.Signature is { State: Core.Pgp.SignatureState.UnknownKey }, "mail signé : clé inconnue");
        Check(reader.CanLookUpKey && keyServer.Requests.Count == 0, "clé inconnue : bouton « Chercher » absent, ou serveur de clés interrogé sans accord");
        Check(!reader.HasAttachments, "la signature est proposée comme pièce jointe");
        await Task.Delay(800);
        await CaptureAsync(hwnd, directory, "23-signature-cle-inconnue.png", report);

        await WithTimeout(reader.LookUpKeyCommand.ExecuteAsync(null), "recherche de la clé");
        Check(
            reader.Signature is { State: Core.Pgp.SignatureState.Valid, Source: Core.Pgp.SignatureKeySource.KeyServer } && keyServer.Requests.Count == 1,
            $"signature non vérifiée après la recherche : {reader.Signature?.State}, {keyServer.Requests.Count} requête(s)");
        Check(reader.SignatureMessage.Contains(SmokeMailService.SignerAddress, StringComparison.Ordinal), "le bandeau ne dit pas qui a signé");
        await Task.Delay(800);
        await CaptureAsync(hwnd, directory, "24-signature-verifiee.png", report);

        settings.Update(s => s.LookUpPgpKeys = true);
        await WithTimeout(reader.ShowAsync(account, SmokeMailService.SignedFolder, messages.Messages[0].Header), "mail signé rouvert");
        await WaitForAsync(() => reader.Signature is { State: Core.Pgp.SignatureState.Valid }, "mail signé rouvert : signature vérifiée");
        Check(keyServer.Requests.Count == 1, "clé redemandée au serveur alors qu'elle était gardée");
        report.Add("Mail signé reçu : signature hors des pièces jointes, clé inconnue signalée sans requête, cherchée sur demande, vérifiée, gardée");
    }

    /// <summary>
    /// Signature OpenPGP : clé créée pour le test, importée dans les Réglages, bouton Signer actif pour l'adresse du
    /// compte, phrase de passe refusée puis acceptée, mail parti signé (PGP/MIME) et vérifié avec la clé publique seule ;
    /// phrase gardée pour la session, puis la clé retirée.
    /// </summary>
    private static async Task SignedMailAsync(MainWindow window, IServiceProvider services, DialogService dialogs, Account account, IntPtr hwnd, string directory, List<string> report)
    {
        var composer = window.Composer;
        var mail = (SmokeMailService)services.GetRequiredService<IMailService>();
        var files = services.GetRequiredService<FileDialogs>();
        var keys = services.GetRequiredService<PgpKeysViewModel>();
        var store = services.GetRequiredService<Core.Pgp.PgpKeyStore>();
        var keyFile = Path.Combine(directory, "cle-secrete-de-test.asc");
        var ring = SmokePgp.CreateKey($"Camille <{account.Address}>", keyFile);

        // Réglages : Kleopatra « détecté » (GnuPG du test, jamais celui de l'ordinateur), sa clé listée puis copiée dans
        // Quai Mail avec sa phrase de passe (refusée, puis acceptée).
        var gnupg = (SmokeGnuPgLocator)services.GetRequiredService<Core.Pgp.IGnuPgLocator>();
        gnupg.Key = (Convert.ToHexString(ring.GetPublicKey().GetFingerprint()), $"Camille <{account.Address}>", File.ReadAllText(keyFile));
        var settings = window.ShowSettingsAsync();
        await WaitForAsync(() => dialogs.Current is SettingsDialog, "réglages (clé OpenPGP)");
        await WaitForAsync(() => keys.HasGnuPg && keys.GnuPgKeys.Count == 1, "Kleopatra détecté dans les Réglages");
        var found = keys.GnuPgKeys[0];
        Check(found.CanImport && !keys.HasKeys, $"clé de Kleopatra non proposée : {found.Status}");
        Check(
            !await WithTimeout(keys.ImportFromGnuPgAsync(found, "pas la bonne"), "phrase de Kleopatra refusée") && keys.IsError && !keys.HasKeys,
            "clé copiée malgré une phrase de passe refusée");
        Check(await WithTimeout(keys.ImportFromGnuPgAsync(found, SmokePgp.Passphrase), "import depuis Kleopatra"), $"clé de Kleopatra non importée : {keys.Message}");
        Check(keys is { HasKeys: true, IsError: false } && keys.Keys.Count == 1 && !keys.GnuPgKeys[0].CanImport, "clé copiée : la ligne de Kleopatra propose encore l'import");
        Check(gnupg.Exports == 2, $"exports demandés à GnuPG : {gnupg.Exports}");
        await Task.Delay(800);
        await CaptureAsync(hwnd, directory, "20-cle-kleopatra.png", report);
        report.Add("Kleopatra détecté : clé listée dans les Réglages, copiée dans Quai Mail avec sa phrase de passe (refusée, puis acceptée)");

        // Sans Kleopatra : fichier exporté (la même clé, remplacée).
        files.SmokeKeyFile = keyFile;
        await WithTimeout(keys.ImportAsync(), "import de la clé OpenPGP");
        Check(keys is { HasKeys: true, IsError: false } && keys.Keys.Count == 1, $"clé OpenPGP non importée : {keys.Message}");
        Check(keys.Keys[0].Key.Addresses.Contains(account.Address), "adresse de la clé");
        await Task.Delay(800);
        await CaptureAsync(hwnd, directory, "20-cle-openpgp.png", report);
        dialogs.Current?.Hide();
        await WithTimeout(settings, "fermeture des réglages");
        foreach (var file in Directory.GetFiles(services.GetRequiredService<AppPaths>().PgpDirectory))
        {
            Check(!File.ReadAllText(file).Contains(SmokePgp.Passphrase, StringComparison.Ordinal), "phrase de passe écrite sur disque");
        }

        // Nouveau message : Signer actif d'office ; phrase refusée, puis acceptée.
        var sent = mail.Sent.Count;
        Check(await WithTimeout(composer.NewAsync(account.Id), "message signé"), "nouveau message non ouvert");
        Check(composer is { CanSign: true, Sign: true }, "bouton Signer inactif malgré la clé");
        composer.To = "Destinataire <destinataire@example.org>";
        composer.Subject = "Message signé";
        composer.Body = "Signé avec OpenPGP par le test de fumée.";
        var sending = composer.SendCommand.ExecuteAsync(null);
        await WaitForAsync(() => dialogs.Current is PassphraseDialog, "phrase de passe demandée");
        var first = (PassphraseDialog)dialogs.Current!;
        first.Passphrase = "pas la bonne";
        dialogs.Choose(ContentDialogResult.Primary);
        await WaitForAsync(() => dialogs.Current is PassphraseDialog { Retry: true } again && again != first, "phrase de passe redemandée");
        Check(mail.Sent.Count == sent, "rien ne doit partir avec une phrase de passe refusée");
        await Task.Delay(800);
        await CaptureAsync(hwnd, directory, "21-phrase-de-passe.png", report);
        ((PassphraseDialog)dialogs.Current!).Passphrase = SmokePgp.Passphrase;
        dialogs.Choose(ContentDialogResult.Primary);
        await WithTimeout(sending, "envoi signé");
        Check(mail.Sent.Count == sent + 1 && !composer.IsOpen, $"mail signé non envoyé : {composer.ErrorMessage}");
        Check(SmokePgp.Verify(mail.Sent[^1], ring, Path.Combine(directory, "destinataire-pgp")), "signature OpenPGP absente ou invalide");
        composer.ShowSent = false;
        report.Add("Signature OpenPGP : clé importée, phrase refusée puis acceptée, mail parti en PGP/MIME, signature vérifiée avec la clé publique");

        // Pendant la session, plus de question ; décoché, le mail part sans signature.
        Check(await WithTimeout(composer.NewAsync(account.Id), "deuxième message signé"), "nouveau message non ouvert");
        composer.To = "destinataire@example.org";
        composer.Subject = "Deuxième";
        composer.Body = "Toujours signé.";
        await WithTimeout(composer.SendCommand.ExecuteAsync(null), "deuxième envoi signé");
        Check(SmokePgp.Verify(mail.Sent[^1], ring, Path.Combine(directory, "destinataire-pgp")), "deuxième mail non signé");
        Check(await WithTimeout(composer.NewAsync(account.Id), "message non signé"), "nouveau message non ouvert");
        composer.Sign = false;
        composer.To = "destinataire@example.org";
        composer.Subject = "Sans signature";
        composer.Body = "Pas signé.";
        await WithTimeout(composer.SendCommand.ExecuteAsync(null), "envoi sans signature");
        Check(mail.Sent[^1].Body is not MimeKit.Cryptography.MultipartSigned, "mail signé alors que Signer était décoché");
        composer.ShowSent = false;

        // Clé retirée (Réglages rouverts : la liste suit, l'ancien dialogue fermé ne gêne pas) : Signer n'est plus proposé.
        settings = window.ShowSettingsAsync();
        await WaitForAsync(() => dialogs.Current is SettingsDialog, "réglages (retrait de la clé)");
        keys.Remove(keys.Keys[0].Key);
        Check(!keys.HasKeys, "clé encore listée");
        dialogs.Current?.Hide();
        await WithTimeout(settings, "fermeture des réglages");
        Check(store.Keys.Count == 0, "clé OpenPGP non retirée");
        Check(await WithTimeout(composer.NewAsync(account.Id), "message sans clé"), "nouveau message non ouvert");
        Check(composer is { CanSign: false, Sign: false }, "Signer encore proposé sans clé");
        composer.Body = "Brouillon sans clé";
        await DiscardAsync(composer, dialogs);
        report.Add("Signature OpenPGP : phrase gardée pour la session, Signer décoché respecté, clé retirée");
    }

    /// <summary>Ferme le message en cours : « Garder ce brouillon ? » → Supprimer.</summary>
    private static async Task DiscardAsync(ComposerViewModel composer, DialogService dialogs)
    {
        var closing = composer.CloseCommand.ExecuteAsync(null);
        await WaitForAsync(() => dialogs.Current is not null, "« Garder ce brouillon ? »");
        dialogs.Choose(ContentDialogResult.Secondary);
        await WithTimeout(closing, "brouillon supprimé");
        Check(!composer.IsOpen, "message encore ouvert après « Supprimer »");
    }

    /// <summary>Bandeau de mise à jour : une release plus récente (fictive, sans réseau) l'affiche.</summary>
    private static async Task UpdateBannerAsync(MainWindow window, IServiceProvider services, IntPtr hwnd, string directory, List<string> report)
    {
        var banner = services.GetRequiredService<UpdateBannerViewModel>();
        await banner.CheckAsync();
        Check(
            banner.IsOpen && banner.ReleasePage?.AbsoluteUri == $"https://github.com/memton80/quai-mail/releases/tag/{ReleaseTag}",
            "le bandeau de mise à jour ne s'affiche pas pour une version plus récente");
        Check(!banner.CanInstallInPlace, "release fictive sans installateur : le bouton doit ouvrir la page de la release");
        await Task.Delay(800);
        await CaptureAsync(hwnd, directory, "6-mise-a-jour.png", report);
        banner.IsOpen = false;
        await Task.Delay(300);
        Check(window.Updates.IsOpen == false, "fermeture du bandeau de mise à jour");
        report.Add("Bandeau de mise à jour : OK");
    }

    public static void Fail(string directory, Exception? exception)
    {
        TryWrite(Path.Combine(directory, "smoke-error.txt"), exception?.ToString() ?? "Erreur inconnue");
        Environment.Exit(1);
    }

    private static async Task CaptureAsync(IntPtr hwnd, string directory, string name, List<string> report)
    {
        var colors = await ScreenCapture.SaveAsync(hwnd, Path.Combine(directory, name));
        report.Add($"Capture {name} : {colors} couleurs");
        Check(colors > 20, $"capture {name} presque uniforme ({colors} couleurs) : fenêtre vide ?");
    }

    private static async Task<T> WithTimeout<T>(Task<T> task, string step)
    {
        await WithTimeout((Task)task, step);
        return await task;
    }

    private static async Task WithTimeout(Task task, string step)
    {
        if (await Task.WhenAny(task, Task.Delay(StepTimeout)) != task)
        {
            throw new TimeoutException($"Étape « {step} » sans réponse après {StepTimeout.TotalSeconds} s.");
        }

        await task;
    }

    /// <summary>Clique un vrai bouton de l'interface (par l'automatisation, comme un lecteur d'écran), une fois affiché.</summary>
    private static async Task ClickAsync(Microsoft.UI.Xaml.DependencyObject root, Func<Button, bool> match, string step)
    {
        Button? button = null;
        await WaitForAsync(() => (button = Find(root, match)) is not null, step);
        new Microsoft.UI.Xaml.Automation.Peers.ButtonAutomationPeer(button!).Invoke();
    }

    private static T? Find<T>(Microsoft.UI.Xaml.DependencyObject root, Func<T, bool> match)
        where T : Microsoft.UI.Xaml.DependencyObject
    {
        if (root is Microsoft.UI.Xaml.UIElement { Visibility: Microsoft.UI.Xaml.Visibility.Collapsed })
        {
            // Caché : un utilisateur ne pourrait pas le cliquer (bouton de conversation d'un mail seul…).
            return null;
        }

        if (root is T control && match(control))
        {
            return control;
        }

        var count = Microsoft.UI.Xaml.Media.VisualTreeHelper.GetChildrenCount(root);
        for (var i = 0; i < count; i++)
        {
            if (Find(Microsoft.UI.Xaml.Media.VisualTreeHelper.GetChild(root, i), match) is { } found)
            {
                return found;
            }
        }

        return null;
    }

    private static async Task WaitForAsync(Func<bool> condition, string step)
    {
        var deadline = DateTime.UtcNow + StepTimeout;
        while (!condition())
        {
            if (DateTime.UtcNow > deadline)
            {
                throw new TimeoutException($"Étape « {step} » non atteinte après {StepTimeout.TotalSeconds} s.");
            }

            await Task.Delay(100);
        }
    }

    private static void Check(bool condition, string what)
    {
        if (!condition)
        {
            throw new InvalidOperationException("Vérification en échec : " + what);
        }
    }

    private static void TryWrite(string path, string text)
    {
        try
        {
            File.WriteAllText(path, text);
        }
        catch (Exception)
        {
            // Rien de plus à faire : le code de sortie signale déjà l'échec.
        }
    }
}

/// <summary>Source de releases du test de fumée : une version plus récente, sans fichier, sans requête réseau.</summary>
internal sealed class SmokeReleaseSource : IReleaseSource
{
    public Task<ReleaseInfo?> GetLatestAsync(CancellationToken cancellationToken = default) =>
        Task.FromResult<ReleaseInfo?>(new ReleaseInfo(SmokeTest.ReleaseTag, []));
}
