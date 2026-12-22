namespace QuaiMail.Core.Models;

public enum AppTheme
{
    /// <summary>Suit le thème de Windows.</summary>
    System,
    Light,
    Dark,
}

/// <summary>Réglages de l'application (fichier <c>settings.json</c>).</summary>
public sealed class AppSettings
{
    public AppTheme Theme { get; set; } = AppTheme.System;

    /// <summary>Images distantes des mails bloquées par défaut (confidentialité : pas de pixel espion). Vrai par défaut.</summary>
    public bool BlockRemoteImages { get; set; } = true;

    /// <summary>Notification de Windows à l'arrivée d'un mail (quand la fenêtre n'est pas au premier plan).</summary>
    public bool ShowNotifications { get; set; } = true;

    /// <summary>
    /// Pastille rouge sur l'icône de Quai Mail dans la barre des tâches : nombre de mails non lus des boîtes de réception
    /// (comme Discord). Vrai par défaut.
    /// </summary>
    public bool ShowUnreadBadge { get; set; } = true;

    /// <summary>
    /// Agent de notification (<c>QuaiMailAgent.exe</c>, zone de notification) : quand Quai Mail est fermé, il surveille
    /// les boîtes de réception et annonce les nouveaux mails. Démarré à la fermeture de Quai Mail. Vrai par défaut.
    /// </summary>
    public bool BackgroundAgent { get; set; } = true;

    /// <summary>Au démarrage, demander à GitHub si une version plus récente est publiée (comme Quai).</summary>
    public bool CheckForUpdates { get; set; } = true;

    /// <summary>
    /// Mail signé avec une clé inconnue : la demander à keys.openpgp.org (empreinte seulement) pour vérifier la
    /// signature. Désactivé, la recherche se fait seulement sur demande (bouton du bandeau).
    /// </summary>
    public bool LookUpPgpKeys { get; set; } = true;

    /// <summary>
    /// Comptes repliés dans le volet de gauche (identifiants internes, jamais les adresses). Tableau remplacé à chaque
    /// changement, jamais modifié en place : <see cref="Clone"/> peut donc le partager.
    /// </summary>
    public string[] CollapsedAccounts { get; set; } = [];

    /// <summary>Volet de gauche réduit en rail d'icônes (bouton « menu » en haut du volet). Déplié par défaut.</summary>
    public bool NavPaneCompact { get; set; }

    /// <summary>Retenir dans le carnet d'adresses celles à qui l'on écrit. Vrai par défaut.</summary>
    public bool RememberRecipients { get; set; } = true;

    /// <summary>Début du texte de chaque mail dans la liste. Vrai par défaut.</summary>
    public bool ShowPreviews { get; set; } = true;

    /// <summary>Taille du texte des mails, en pour cent (voir <c>ReaderPage.TextSizes</c>).</summary>
    public int ReaderTextSize { get; set; } = 100;

    /// <summary>Une ligne par conversation dans la liste des mails. Coupé par défaut.</summary>
    public bool GroupConversations { get; set; }

    /// <summary>Ordre de la liste des mails.</summary>
    public Mail.MessageSort MessageSort { get; set; }

    /// <summary>Secondes laissées pour annuler un envoi (0 : le mail part tout de suite).</summary>
    public int UndoSendSeconds { get; set; } = 10;

    /// <summary>Largeur du volet des comptes et dossiers (déployé).</summary>
    public int NavPaneWidth { get; set; } = PaneWidths.DefaultNav;

    /// <summary>Largeur de la liste des mails.</summary>
    public int ListPaneWidth { get; set; } = PaneWidths.DefaultList;

    /// <summary>Taille et position de la fenêtre à la dernière fermeture (<c>null</c> : jamais notées).</summary>
    public WindowPlacement? Window { get; set; }

    public AppSettings Clone() => (AppSettings)MemberwiseClone();

    /// <summary>
    /// Reprend les réglages d'une sauvegarde, sauf ce qui dépend de cet ordinateur : place de la fenêtre, comptes repliés.
    /// </summary>
    public void RestoreFrom(AppSettings saved)
    {
        ArgumentNullException.ThrowIfNull(saved);
        Theme = saved.Theme;
        BlockRemoteImages = saved.BlockRemoteImages;
        ShowNotifications = saved.ShowNotifications;
        ShowUnreadBadge = saved.ShowUnreadBadge;
        BackgroundAgent = saved.BackgroundAgent;
        CheckForUpdates = saved.CheckForUpdates;
        LookUpPgpKeys = saved.LookUpPgpKeys;
        NavPaneCompact = saved.NavPaneCompact;
        RememberRecipients = saved.RememberRecipients;
        ShowPreviews = saved.ShowPreviews;
        ReaderTextSize = saved.ReaderTextSize;
        GroupConversations = saved.GroupConversations;
        MessageSort = saved.MessageSort;
        UndoSendSeconds = saved.UndoSendSeconds;
        NavPaneWidth = saved.NavPaneWidth;
        ListPaneWidth = saved.ListPaneWidth;
    }

    /// <summary>Ramène les valeurs dans leurs bornes (fichier modifié à la main, ancienne version…).</summary>
    public void Normalize()
    {
        if (!Enum.IsDefined(Theme))
        {
            Theme = AppTheme.System;
        }

        if (!Enum.IsDefined(MessageSort))
        {
            MessageSort = Mail.MessageSort.Newest;
        }

        ReaderTextSize = Reading.ReaderPage.TextSizes.MinBy(size => Math.Abs((long)size - ReaderTextSize));
        UndoSendSeconds = Math.Clamp(UndoSendSeconds, 0, 60);
        NavPaneWidth = Math.Clamp(NavPaneWidth, PaneWidths.MinNav, PaneWidths.MaxNav);
        ListPaneWidth = Math.Clamp(ListPaneWidth, PaneWidths.MinList, PaneWidths.MaxList);
        if (Window is { IsValid: false })
        {
            Window = null;
        }

        CollapsedAccounts = CollapsedAccounts is null
            ? []
            : [.. CollapsedAccounts.Where(id => !string.IsNullOrWhiteSpace(id)).Distinct(StringComparer.Ordinal)];
    }
}
