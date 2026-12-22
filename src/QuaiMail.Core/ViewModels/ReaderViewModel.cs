using System.Collections.ObjectModel;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using QuaiMail.Core.Accounts;
using QuaiMail.Core.Localization;
using QuaiMail.Core.Mail;
using QuaiMail.Core.Pgp;
using QuaiMail.Core.Reading;
using QuaiMail.Core.Safety;
using QuaiMail.Core.Services;
using QuaiMail.Core.Storage;

namespace QuaiMail.Core.ViewModels;

/// <summary>
/// Volet de lecture : le mail ouvert (en-têtes natifs, corps nettoyé dans la WebView2 verrouillée), ses pièces jointes,
/// lu / non lu, étoile. Images distantes bloquées sauf demande (« Afficher les images ») ou réglage contraire. Liens :
/// ouverts dans le navigateur seulement après confirmation, adresse réelle affichée. Expéditeur sûr (liste locale) :
/// affichage normal, images comprises ; sinon mode méfiant (bandeau, indices de hameçonnage, liens trompeurs signalés),
/// et un échec des contrôles d'authentification suspend la confiance.
/// </summary>
public sealed partial class ReaderViewModel : ObservableObject
{
    private readonly IMailService _mail;
    private readonly MessageLoader _loader;
    private readonly Cache.MailCache? _cache;
    private readonly ISettingsService _settings;
    private readonly IDialogService _dialogs;
    private readonly IFileDialogs _files;
    private readonly ILauncher _launcher;
    private readonly IStrings _strings;
    private readonly ReaderTemplate _template;
    private readonly ILogger _logger;
    private readonly IAttachmentSafety? _safety;
    private readonly TrustedSenders? _trusted;
    private readonly SignatureChecker? _signatures;
    private readonly IUnsubscriber? _unsubscriber;
    private IReadOnlySet<string> _deceptiveHosts = new HashSet<string>();
    private CancellationTokenSource? _loading;
    private Account? _account;
    private string? _folder;
    private MessageHeader? _header;
    private bool _imagesAllowed;
    private bool _markWhenShown;
    private MessageContent? _content;

    public ReaderViewModel(
        IMailService mail,
        ISettingsService settings,
        IDialogService dialogs,
        IFileDialogs files,
        ILauncher launcher,
        IStrings strings,
        ReaderTemplate template,
        ILogger<ReaderViewModel>? logger = null,
        Cache.MailCache? cache = null,
        IAttachmentSafety? safety = null,
        TrustedSenders? trusted = null,
        SignatureChecker? signatures = null,
        IUnsubscriber? unsubscriber = null)
    {
        _unsubscriber = unsubscriber;
        _mail = mail;
        _loader = new MessageLoader(mail, cache);
        _signatures = signatures;
        _safety = safety;
        _trusted = trusted;
        _cache = cache;
        _settings = settings;
        _dialogs = dialogs;
        _files = files;
        _launcher = launcher;
        _strings = strings;
        _template = template;
        _logger = logger ?? (ILogger)NullLogger.Instance;
        Subject = string.Empty;
        From = string.Empty;
        To = string.Empty;
        Cc = string.Empty;
        DateText = string.Empty;
        SafetyTitle = string.Empty;
        SafetyMessage = string.Empty;
        TrustAddressText = string.Empty;
        TrustDomainText = string.Empty;
        SignatureTitle = string.Empty;
        SignatureMessage = string.Empty;
        LookUpKeyText = string.Empty;
        EncryptionTitle = string.Empty;
        EncryptionMessage = string.Empty;
        if (trusted is not null)
        {
            trusted.Changed += OnTrustChanged;
        }
    }

    /// <summary>Une nouvelle page est prête (<see cref="Page"/>) : la vue la charge dans la WebView2.</summary>
    public event EventHandler? PageChanged;

    /// <summary>Lu / non lu ou étoile changé : la liste et le cache suivent.</summary>
    public event EventHandler<MessageChange>? HeaderChanged;

    /// <summary>
    /// Volet caché par le message en cours d'écriture. Un mail ouvert dessous n'est pas marqué lu tant qu'il n'est pas
    /// visible ; il l'est dès que la rédaction se ferme ou passe de côté.
    /// </summary>
    public bool IsCovered
    {
        get;
        set
        {
            field = value;
            if (!value && _markWhenShown)
            {
                _markWhenShown = false;
                _ = SetFlagsAsync(seen: true, flagged: null, quiet: true);
            }
        }
    }

    /// <summary>Compte du mail affiché (pour y répondre).</summary>
    public Account? Account => _account;

    /// <summary>Compte modifié : le mail affiché utilise ses nouveaux réglages.</summary>
    internal void UseAccount(Account account)
    {
        if (_account?.Id == account.Id)
        {
            _account = account;
        }
    }

    /// <summary>Dossier du mail affiché.</summary>
    public string? Folder => _folder;

    /// <summary>UID du mail affiché.</summary>
    public uint? Uid => _header?.Uid;

    /// <summary>En-tête du mail affiché.</summary>
    internal MessageHeader? Header => _header;

    /// <summary>Fenêtre de mail refermée : plus rien ne tient ce view-model (celui du volet de lecture vit autant que Quai Mail).</summary>
    public void Detach()
    {
        Clear();
        if (_trusted is not null)
        {
            _trusted.Changed -= OnTrustChanged;
        }
    }

    /// <summary>Mail affiché (pour servir ses images jointes à la WebView2, et y répondre).</summary>
    public MessageContent? Content
    {
        get => _content;
        private set => SetProperty(ref _content, value);
    }

    /// <summary>Page HTML complète à afficher (gabarit, politique CSP, corps nettoyé).</summary>
    public string? Page { get; private set; }

    /// <summary>Numéro de la page affichée : change à chaque nouvelle page (adresse locale unique).</summary>
    public int PageNumber { get; private set; }

    public ObservableCollection<AttachmentInfo> Attachments { get; } = [];

    [ObservableProperty]
    public partial bool HasMessage { get; set; }

    [ObservableProperty]
    public partial bool IsLoading { get; set; }

    [ObservableProperty]
    public partial string Subject { get; set; }

    [ObservableProperty]
    public partial string From { get; set; }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasCc))]
    public partial string To { get; set; }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasCc))]
    public partial string Cc { get; set; }

    public bool HasCc => !string.IsNullOrEmpty(Cc);

    [ObservableProperty]
    public partial string DateText { get; set; }

    [ObservableProperty]
    public partial bool IsRead { get; set; }

    [ObservableProperty]
    public partial bool IsFlagged { get; set; }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(OffersImages))]
    public partial int BlockedImages { get; set; }

    /// <summary>Les images distantes de ce mail sont affichées (demandées, ou réglage « Bloquer » désactivé).</summary>
    public bool RemoteImagesShown => _imagesAllowed && Content is not null;

    /// <summary>Des images distantes ont été bloquées : bandeau « Afficher les images ».</summary>
    public bool OffersImages => BlockedImages > 0;

    [ObservableProperty]
    public partial bool HasAttachments { get; set; }

    /// <summary>Au moins deux pièces jointes : « Tout enregistrer » est proposé.</summary>
    [ObservableProperty]
    public partial bool HasSeveralAttachments { get; set; }

    /// <summary>« 3 pièces jointes enregistrées dans … », jusqu'au prochain mail.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasSaveStatus))]
    public partial string? SaveStatus { get; set; }

    public bool HasSaveStatus => SaveStatus is not null;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasError))]
    public partial string? ErrorMessage { get; set; }

    public bool HasError => ErrorMessage is not null;

    /// <summary>Mail du dossier Brouillons : « Reprendre » le rouvre dans la rédaction.</summary>
    [ObservableProperty]
    public partial bool IsDraft { get; set; }

    /// <summary>Mail avec une invitation d'agenda : un bandeau dit quoi, quand, où et par qui.</summary>
    [ObservableProperty]
    public partial bool HasInvitation { get; set; }

    [ObservableProperty]
    public partial string? InvitationTitle { get; set; }

    [ObservableProperty]
    public partial string? InvitationMessage { get; set; }

    /// <summary>Accepter, Peut-être, Refuser : pas pour sa propre invitation, ni pour une annulation ou une réponse.</summary>
    [ObservableProperty]
    public partial bool CanAnswerInvitation { get; set; }

    /// <summary>Prépare la réponse à l'invitation affichée (posé par la fenêtre : la rédaction de Quai Mail).</summary>
    public Func<Invitations.InvitationAnswer, Task>? AnswerInvitation { get; set; }

    [RelayCommand]
    private Task AcceptInvitationAsync() => AnswerInvitation?.Invoke(Invitations.InvitationAnswer.Accepted) ?? Task.CompletedTask;

    [RelayCommand]
    private Task MaybeInvitationAsync() => AnswerInvitation?.Invoke(Invitations.InvitationAnswer.Tentative) ?? Task.CompletedTask;

    [RelayCommand]
    private Task DeclineInvitationAsync() => AnswerInvitation?.Invoke(Invitations.InvitationAnswer.Declined) ?? Task.CompletedTask;

    private void ShowInvitation(MessageContent? content, Account? account)
    {
        var invitation = content?.Invitation;
        HasInvitation = invitation is not null;
        CanAnswerInvitation = invitation is { Kind: Invitations.InvitationKind.Request } && account is not null
            && MailAddressRules.IsValidAddress(invitation.OrganizerAddress) && !account.Owns(invitation.OrganizerAddress);
        if (invitation is null)
        {
            InvitationTitle = InvitationMessage = null;
            return;
        }

        var title = invitation.Title.Length > 0 ? invitation.Title : _strings.Get("Draft_NoSubject");
        InvitationTitle = _strings.Format(
            invitation.Kind switch
            {
                Invitations.InvitationKind.Cancel => "Invitation_CancelTitle",
                Invitations.InvitationKind.Reply => "Invitation_ReplyTitle",
                _ => "Invitation_RequestTitle",
            },
            title);
        var lines = new List<string?>
        {
            invitation.GuestAnswer switch
            {
                Invitations.InvitationAnswer.Accepted => _strings.Format("Invitation_GuestAccepted", invitation.Guest),
                Invitations.InvitationAnswer.Tentative => _strings.Format("Invitation_GuestTentative", invitation.Guest),
                Invitations.InvitationAnswer.Declined => _strings.Format("Invitation_GuestDeclined", invitation.Guest),
                _ => null,
            },
            When(invitation),
            invitation.IsRecurring ? _strings.Get("Invitation_Repeats") : null,
            invitation.Location.Length > 0 ? _strings.Format("Invitation_Where", invitation.Location) : null,
            invitation.Kind != Invitations.InvitationKind.Reply && invitation.OrganizerAddress.Length > 0
                ? _strings.Format("Invitation_Who", invitation.OrganizerName.Length > 0 ? $"{invitation.OrganizerName} <{invitation.OrganizerAddress}>" : invitation.OrganizerAddress)
                : null,
        };
        InvitationMessage = string.Join("\n", lines.OfType<string>());
    }

    /// <summary>« mardi 22 décembre 2026, de 14:00 à 15:00 », à l'heure de cet ordinateur.</summary>
    private string? When(Invitations.Invitation invitation)
    {
        var culture = System.Globalization.CultureInfo.CurrentCulture;
        if (invitation.Start is not { } start)
        {
            return null;
        }

        var sameDay = invitation.End is not { } end || end.Date == start.Date;
        if (invitation.IsAllDay)
        {
            return sameDay ? _strings.Format("Invitation_AllDay", start.ToString("D", culture)) : _strings.Format("Invitation_Span", start.ToString("D", culture), invitation.End!.Value.ToString("D", culture));
        }

        return invitation.End is not { } stop ? start.ToString("f", culture)
            : sameDay ? _strings.Format("Invitation_Hours", start.ToString("D", culture), start.ToString("t", culture), stop.ToString("t", culture))
            : _strings.Format("Invitation_Span", start.ToString("f", culture), stop.ToString("f", culture));
    }

    /// <summary>Mail d'une liste de diffusion : « Se désabonner » est proposé.</summary>
    [ObservableProperty]
    public partial bool CanUnsubscribe { get; set; }

    /// <summary>Mail du dossier Indésirables : « Ce n'est pas un indésirable » remplace « Indésirable ».</summary>
    [ObservableProperty]
    public partial bool IsJunk { get; set; }

    /// <summary>Mail chiffré (OpenPGP, S/MIME) : un bandeau explique pourquoi rien ne s'affiche et quoi faire.</summary>
    [ObservableProperty]
    public partial bool IsEncrypted { get; set; }

    [ObservableProperty]
    public partial string EncryptionTitle { get; set; }

    [ObservableProperty]
    public partial string EncryptionMessage { get; set; }

    /// <summary>Confiance dans l'expéditeur du mail affiché.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasSafetyNotice))]
    public partial SenderStatus Sender { get; set; }

    /// <summary>Mode méfiant : bandeau en tête du mail.</summary>
    public bool HasSafetyNotice => Sender is SenderStatus.Unknown or SenderStatus.Suspicious or SenderStatus.Spoofed;

    [ObservableProperty]
    public partial string SafetyTitle { get; set; }

    /// <summary>Pourquoi se méfier, une raison par ligne.</summary>
    [ObservableProperty]
    public partial string SafetyMessage { get; set; }

    /// <summary>« Faire confiance » proposé (jamais quand l'authentification a échoué).</summary>
    [ObservableProperty]
    public partial bool CanTrustSender { get; set; }

    /// <summary>« Tout le domaine » proposé (jamais pour une messagerie ouverte à tous).</summary>
    [ObservableProperty]
    public partial bool CanTrustDomain { get; set; }

    [ObservableProperty]
    public partial string TrustAddressText { get; set; }

    [ObservableProperty]
    public partial string TrustDomainText { get; set; }

    /// <summary>Mail signé en OpenPGP : bandeau de la signature (vérification, verdict, clé trouvée ou inconnue).</summary>
    [ObservableProperty]
    public partial bool HasSignature { get; set; }

    /// <summary>Dernier verdict (<c>null</c> pendant la vérification).</summary>
    [ObservableProperty]
    public partial SignatureReport? Signature { get; set; }

    [ObservableProperty]
    public partial SignatureLevel SignatureLevel { get; set; }

    [ObservableProperty]
    public partial string SignatureTitle { get; set; }

    [ObservableProperty]
    public partial string SignatureMessage { get; set; }

    /// <summary>« Chercher sur keys.openpgp.org » (recherche automatique désactivée) ou « Réessayer » (pas de réponse).</summary>
    [ObservableProperty]
    public partial bool CanLookUpKey { get; set; }

    [ObservableProperty]
    public partial string LookUpKeyText { get; set; }

    /// <summary>
    /// Ouvre un mail : en-têtes tout de suite, puis le contenu (du cache s'il a déjà été lu, même sans connexion) ; marqué
    /// lu sur le serveur s'il ne l'était pas.
    /// </summary>
    public async Task ShowAsync(Account account, string folder, MessageHeader header)
    {
        _loading?.Cancel();
        _loading?.Dispose();
        var cancellation = _loading = new CancellationTokenSource();
        _account = account;
        _folder = folder;
        _header = header;
        _imagesAllowed = !_settings.Current.BlockRemoteImages;
        _markWhenShown = false;
        Content = null;
        HasMessage = true;
        ErrorMessage = null;
        Subject = string.IsNullOrWhiteSpace(header.Subject) ? _strings.Get("Draft_NoSubject") : header.Subject;
        From = string.IsNullOrWhiteSpace(header.FromName) ? header.FromAddress : $"{header.FromName} <{header.FromAddress}>";
        To = string.Empty;
        Cc = string.Empty;
        DateText = header.Date == DateTimeOffset.MinValue ? string.Empty : header.Date.ToLocalTime().ToString("f", System.Globalization.CultureInfo.CurrentCulture);
        IsRead = header.IsRead;
        IsFlagged = header.IsFlagged;
        IsDraft = RoleOf(account, folder) == FolderRole.Drafts;
        IsJunk = RoleOf(account, folder) == FolderRole.Junk;
        BlockedImages = 0;
        ResetAttachments();
        ResetSender();
        ResetSignature();
        ExplainEncryption(null);
        CanUnsubscribe = false;
        ShowInvitation(null, null);
        SetPage(string.Empty);

        IsLoading = true;
        try
        {
            var content = await _loader.LoadAsync(account, folder, header.Uid, cancellation.Token);
            if (cancellation.IsCancellationRequested)
            {
                return;
            }

            Content = content;

            // Le mail complet fait foi (la liste n'a que l'enveloppe).
            if (!string.IsNullOrWhiteSpace(content.Subject))
            {
                Subject = content.Subject;
            }

            if (!string.IsNullOrWhiteSpace(content.FromAddress))
            {
                From = content.From;
            }

            To = content.To;
            Cc = content.Cc;
            foreach (var attachment in content.Attachments)
            {
                Attachments.Add(attachment);
            }

            HasAttachments = Attachments.Count > 0;
            HasSeveralAttachments = Attachments.Count > 1;
            ExplainEncryption(content);
            EvaluateSender();
            CanUnsubscribe = content.Unsubscribe is not null && RoleOf(account, folder) is not (FolderRole.Sent or FolderRole.Drafts);
            ShowInvitation(content, account);
            Render();

            // Signature OpenPGP : vérifiée à part (la clé peut devoir être demandée au serveur de clés).
            if (content.IsPgpSigned && _signatures is not null)
            {
                _ = CheckSignatureAsync(content, _settings.Current.LookUpPgpKeys, cancellation.Token);
            }
        }
        catch (MailConnectionException ex) when (!cancellation.IsCancellationRequested)
        {
            ErrorMessage = MailErrors.Describe(_strings, ex);
            return;
        }
        catch (OperationCanceledException) when (cancellation.IsCancellationRequested)
        {
            return;
        }
        finally
        {
            if (!cancellation.IsCancellationRequested)
            {
                IsLoading = false;
            }
        }

        if (header.IsRead)
        {
            return;
        }

        if (IsCovered)
        {
            _markWhenShown = true;
        }
        else
        {
            await SetFlagsAsync(seen: true, flagged: null, quiet: true);
        }
    }

    /// <summary>« Afficher les images » : ce mail-ci seulement, ses images distantes chargées.</summary>
    [RelayCommand]
    public void ShowImages()
    {
        if (Content is null || _imagesAllowed)
        {
            return;
        }

        _imagesAllowed = true;
        Render();
    }

    /// <summary>« Faire confiance à cette adresse » : ses mails s'affichent normalement, images comprises.</summary>
    [RelayCommand]
    public void TrustSender()
    {
        if (CanTrustSender && Content is { } content && _trusted?.TrustAddress(content.FromAddress) == true)
        {
            _logger.LogInformation("Expéditeur ajouté aux expéditeurs sûrs");
        }
    }

    /// <summary>« Faire confiance à tout le domaine » (sauf messagerie ouverte à tous).</summary>
    [RelayCommand]
    public void TrustDomain()
    {
        if (CanTrustDomain && Content is { } content && MailAddressRules.TryGetDomain(content.FromAddress, out var domain)
            && _trusted?.TrustDomain(domain) == true)
        {
            _logger.LogInformation("Domaine ajouté aux expéditeurs sûrs");
        }
    }

    [RelayCommand]
    public Task ToggleReadAsync() => SetFlagsAsync(seen: !IsRead, flagged: null);

    [RelayCommand]
    public Task ToggleFlagAsync() => SetFlagsAsync(seen: null, flagged: !IsFlagged);

    /// <summary>
    /// Écrire à l'adresse d'un lien <c>mailto:</c> depuis ce compte (posé par la fenêtre : la rédaction de Quai Mail).
    /// </summary>
    public Func<Compose.MailtoLink, string?, Task<bool>>? Compose { get; set; }

    /// <summary>
    /// Un lien du mail : seulement http, https et mailto, et seulement après confirmation montrant l'adresse réelle
    /// (pas le texte du lien, qui peut mentir). Lien dont le texte annonçait une autre adresse, ou expéditeur pas sûr :
    /// la confirmation le dit. Un lien <c>mailto:</c> ouvre directement un brouillon : l'adresse réelle s'y voit, et rien ne
    /// part sans le bouton Envoyer.
    /// </summary>
    public async Task<bool> OpenLinkAsync(Uri uri)
    {
        ArgumentNullException.ThrowIfNull(uri);
        if (!uri.IsAbsoluteUri || uri.Scheme is not ("http" or "https" or "mailto"))
        {
            _logger.LogInformation("Lien refusé (schéma {Scheme})", uri.IsAbsoluteUri ? uri.Scheme : "relatif");
            return false;
        }

        if (uri.Host.EndsWith("." + HtmlCleaner.LocalDomain, StringComparison.OrdinalIgnoreCase))
        {
            // La page d'un mail, abandonnée pour le suivant avant d'être affichée : l'affichage la signale comme un lien.
            return false;
        }

        if (uri.Scheme == "mailto" && Compose is { } compose && Core.Compose.MailtoLink.TryParse(uri.OriginalString, out var link))
        {
            return await compose(link, _account?.Id);
        }

        var message = _strings.Format("Link_Message", uri.AbsoluteUri, uri.IsDefaultPort || uri.Scheme == "mailto" ? uri.Host : $"{uri.Host}:{uri.Port}");
        var deceptive = uri.Scheme != "mailto" && _deceptiveHosts.Contains(uri.IdnHost);
        if (deceptive)
        {
            message = _strings.Get("Link_Deceptive") + "\n\n" + message;
        }
        else if (HasSafetyNotice)
        {
            message += "\n\n" + _strings.Get("Link_UnknownSender");
        }

        var confirmed = await _dialogs.ConfirmAsync(
            _strings.Get(uri.Scheme == "mailto" ? "Link_MailTitle" : "Link_Title"),
            message,
            _strings.Get("Link_Open"),
            isDestructive: deceptive);
        return confirmed && _launcher.Open(uri);
    }

    /// <summary>
    /// Enregistre une pièce jointe là où l'utilisateur le choisit (écriture d'un bloc : jamais de fichier à moitié écrit),
    /// puis la fait marquer « venue d'Internet » par Windows (antivirus, SmartScreen à l'ouverture). Jamais ouverte
    /// automatiquement ; un type exécutable est signalé avant ; un fichier bloqué par Windows est retiré.
    /// </summary>
    public async Task<string?> SaveAttachmentAsync(AttachmentInfo attachment)
    {
        if (Content is not { } content)
        {
            return null;
        }

        if (attachment.IsExecutable
            && !await _dialogs.ConfirmAsync(
                _strings.Get("Attachment_DangerTitle"),
                _strings.Format("Attachment_DangerMessage", attachment.FileName),
                _strings.Get("Attachment_SaveAnyway"),
                isDestructive: true))
        {
            return null;
        }

        return await SaveAsync(attachment.FileName, attachment.Size, (stream, ct) => content.WriteAttachmentAsync(attachment.Index, stream, ct));
    }

    /// <summary>
    /// « Enregistrer le mail… » : le mail entier, tel que reçu (pièces jointes comprises), dans un fichier .eml que les autres
    /// logiciels de mail savent lire.
    /// </summary>
    [RelayCommand]
    public async Task<string?> ExportAsync()
    {
        if (Content is not { } content)
        {
            return null;
        }

        var subject = string.IsNullOrWhiteSpace(content.Subject) ? _strings.Get("Reader_ExportName") : content.Subject.Trim();
        var name = AttachmentRules.SafeFileName(Agent.NewMailSummary.Clip(subject.Replace('/', '-').Replace('\\', '-'), 80).TrimEnd('…', '.', ' ') + ".eml");
        SaveStatus = null;
        var path = await SaveAsync(name, null, content.WriteMessageAsync);
        if (path is not null && ReferenceEquals(Content, content))
        {
            SaveStatus = _strings.Format("Reader_Exported", path);
        }

        return path;
    }

    /// <summary>
    /// « Se désabonner », toujours après confirmation. En un clic si la liste le permet et que le serveur de réception a
    /// confirmé l'expéditeur (sinon un faux mail ferait appeler n'importe quelle adresse) ; à défaut la page de la liste, ou un
    /// mail prêt que l'utilisateur envoie lui-même.
    /// </summary>
    [RelayCommand]
    public async Task UnsubscribeAsync()
    {
        if (Content is not { Unsubscribe: { } way } content || _account is not { } account)
        {
            return;
        }

        SaveStatus = null;
        if (way.OneClick is { } address && _unsubscriber is not null && Sender != SenderStatus.Spoofed && IsAuthenticated(content, account))
        {
            if (!await _dialogs.ConfirmAsync(_strings.Get("Unsubscribe_Title"), _strings.Format("Unsubscribe_Message", content.From, address.Host), _strings.Get("Unsubscribe_Confirm")))
            {
                return;
            }

            var accepted = await _unsubscriber.UnsubscribeAsync(address);
            if (ReferenceEquals(Content, content))
            {
                SaveStatus = _strings.Format(accepted ? "Unsubscribe_Done" : "Unsubscribe_Refused", address.Host);
            }

            if (accepted)
            {
                return;
            }
        }

        if (way.Page is { } page)
        {
            await OpenLinkAsync(page);
        }
        else if (way.Mail is { } mail && Compose is { } compose)
        {
            await compose(mail, account.Id);
        }
    }

    /// <summary>« Agrandir le texte » (Ctrl +) : pour tous les mails, gardé dans les réglages.</summary>
    [RelayCommand]
    public void LargerText() => ChangeTextSize(+1);

    /// <summary>« Réduire le texte » (Ctrl -).</summary>
    [RelayCommand]
    public void SmallerText() => ChangeTextSize(-1);

    /// <summary>« Taille normale » (Ctrl 0).</summary>
    [RelayCommand]
    public void ResetTextSize() => SetTextSize(100);

    private void ChangeTextSize(int step)
    {
        var sizes = ReaderPage.TextSizes.ToList();
        SetTextSize(sizes[Math.Clamp(sizes.IndexOf(_settings.Current.ReaderTextSize) + step, 0, sizes.Count - 1)]);
    }

    private void SetTextSize(int size)
    {
        if (size != _settings.Current.ReaderTextSize)
        {
            _settings.Update(s => s.ReaderTextSize = size);
            Render();
        }
    }

    /// <summary>« En-têtes complets » du mail affiché.</summary>
    [RelayCommand]
    public Task ShowHeadersAsync() =>
        Content is { } content ? _dialogs.ShowTextAsync(_strings.Get("Reader_Headers"), content.RawHeaders()) : Task.CompletedTask;

    /// <summary>Demande où enregistrer un fichier, puis l'écrit. Un échec est toujours dit ; un fichier bloqué par Windows est retiré.</summary>
    /// <returns>Le chemin du fichier, <c>null</c> s'il n'a pas été enregistré.</returns>
    private async Task<string?> SaveAsync(string fileName, long? size, Func<Stream, CancellationToken, Task> write)
    {
        // Le sélecteur de Windows peut échouer (COMException) : jamais en silence, l'utilisateur doit le savoir.
        string? path;
        try
        {
            path = await _files.PickSaveLocationAsync(fileName);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            _logger.LogWarning("Sélecteur d'enregistrement en échec ({Error}, 0x{Code:X8})", ex.GetType().Name, ex.HResult);
            await _dialogs.ShowErrorAsync(_strings.Get("Attachment_SaveFailedTitle"), _strings.Get("Attachment_PickerFailedMessage"));
            return null;
        }

        if (path is null)
        {
            _logger.LogInformation("Enregistrement annulé (aucun emplacement choisi)");
            return null;
        }

        switch (await WriteFileAsync(path, size, write))
        {
            case SaveResult.Saved:
                return path;
            case SaveResult.Blocked:
                await _dialogs.ShowErrorAsync(_strings.Get("Attachment_BlockedTitle"), _strings.Get("Attachment_BlockedMessage"));
                return null;
            default:
                await _dialogs.ShowErrorAsync(_strings.Get("Attachment_SaveFailedTitle"), _strings.Get("Attachment_SaveFailedMessage"));
                return null;
        }
    }

    /// <summary>
    /// « Tout enregistrer » : toutes les pièces jointes dans un dossier choisi, avec les mêmes protections que l'une d'elles.
    /// Une seule question pour les types exécutables (« Annuler » n'enregistre rien) ; aucun fichier existant n'est remplacé ;
    /// ce qui n'a pas pu l'être est dit à la fin.
    /// </summary>
    /// <returns>Le nombre de fichiers enregistrés.</returns>
    [RelayCommand]
    public async Task<int> SaveAllAttachmentsAsync()
    {
        if (Content is not { } content || Attachments.Count == 0)
        {
            return 0;
        }

        SaveStatus = null;
        var all = Attachments.ToList();
        var dangerous = all.Where(a => a.IsExecutable).Select(a => a.FileName).ToList();
        if (dangerous.Count > 0
            && !await _dialogs.ConfirmAsync(
                _strings.Get("Attachment_DangerTitle"),
                _strings.Format("Attachment_DangerManyMessage", string.Join(", ", dangerous)),
                _strings.Get("Attachment_SaveAnyway"),
                isDestructive: true))
        {
            return 0;
        }

        string? directory;
        try
        {
            directory = await _files.PickFolderAsync();
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            _logger.LogWarning("Sélecteur de dossier en échec ({Error}, 0x{Code:X8})", ex.GetType().Name, ex.HResult);
            await _dialogs.ShowErrorAsync(_strings.Get("Attachment_SaveFailedTitle"), _strings.Get("Attachment_PickerFailedMessage"));
            return 0;
        }

        if (directory is null)
        {
            return 0;
        }

        var saved = 0;
        var refused = new List<string>();
        foreach (var attachment in all)
        {
            if (await WriteFileAsync(AttachmentRules.FreePath(directory, attachment.FileName), attachment.Size, (stream, ct) => content.WriteAttachmentAsync(attachment.Index, stream, ct)) == SaveResult.Saved)
            {
                saved++;
            }
            else
            {
                refused.Add(attachment.FileName);
            }
        }

        if (saved > 0 && ReferenceEquals(Content, content))
        {
            SaveStatus = _strings.Format("Attachment_SavedMany", saved, directory);
        }

        if (refused.Count > 0)
        {
            await _dialogs.ShowErrorAsync(_strings.Get("Attachment_SaveFailedTitle"), _strings.Format("Attachment_SaveManyFailed", string.Join(", ", refused)));
        }

        return saved;
    }

    private enum SaveResult
    {
        Saved,
        Failed,
        Blocked,
    }

    /// <summary>
    /// Écrit une pièce jointe (ou le mail entier) d'un bloc puis la fait marquer « venue d'Internet » par Windows ; bloquée par
    /// l'antivirus, elle est retirée.
    /// </summary>
    private async Task<SaveResult> WriteFileAsync(string path, long? size, Func<Stream, CancellationToken, Task> write)
    {
        try
        {
            await AtomicFile.WriteAsync(path, write);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            _logger.LogWarning("Fichier non enregistré ({Error}, 0x{Code:X8})", ex.GetType().Name, ex.HResult);
            return SaveResult.Failed;
        }

        var verdict = _safety is null ? SavedFileVerdict.Unmarked : await _safety.MarkAsync(path);
        if (verdict == SavedFileVerdict.Blocked)
        {
            _logger.LogWarning("Pièce jointe bloquée par Windows (antivirus ou stratégie de sécurité), fichier retiré");
            try
            {
                File.Delete(path);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                _logger.LogWarning("Pièce jointe bloquée impossible à retirer ({Error})", ex.GetType().Name);
            }

            return SaveResult.Blocked;
        }

        if (verdict == SavedFileVerdict.Unmarked)
        {
            _logger.LogWarning("Pièce jointe enregistrée sans marque du web (volume sans flux NTFS ?)");
        }

        _logger.LogInformation("Fichier enregistré ({Size} octets)", size?.ToString(System.Globalization.CultureInfo.InvariantCulture) ?? "?");
        return SaveResult.Saved;
    }

    private void ResetAttachments()
    {
        Attachments.Clear();
        HasAttachments = false;
        HasSeveralAttachments = false;
        SaveStatus = null;
    }

    /// <summary>« Ajouter au carnet d'adresses » : l'expéditeur du mail affiché (posé par la fenêtre).</summary>
    public Contacts.ContactBook? Contacts { get; set; }

    [RelayCommand]
    public void AddSenderToContacts()
    {
        if (Content is { } content && Contacts?.Add(content.FromName, content.FromAddress) == true)
        {
            SaveStatus = _strings.Format("Contacts_Added", content.From);
        }
        else if (Content is { } known)
        {
            SaveStatus = _strings.Format("Contacts_Already", known.From);
        }
    }

    /// <summary>Plus aucun mail ouvert (autre dossier, compte retiré).</summary>
    public void Clear()
    {
        _loading?.Cancel();
        _markWhenShown = false;
        _account = null;
        _folder = null;
        _header = null;
        Content = null;
        HasMessage = false;
        IsDraft = false;
        IsJunk = false;
        CanUnsubscribe = false;
        ShowInvitation(null, null);
        IsLoading = false;
        ErrorMessage = null;
        BlockedImages = 0;
        ResetAttachments();
        ResetSender();
        ResetSignature();
        ExplainEncryption(null);
        SetPage(string.Empty);
    }

    /// <summary>Mail que Quai Mail ne sait pas ouvrir : ce qu'il est, et avec quoi le lire (la pièce jointe à enregistrer).</summary>
    private void ExplainEncryption(MessageContent? content)
    {
        var kind = content?.Encryption ?? MailEncryption.None;
        var file = content?.Attachments is [.., var last] ? last.FileName : null;
        EncryptionTitle = kind == MailEncryption.None ? string.Empty
            : _strings.Get(kind == MailEncryption.SmimeSigned ? "Encrypted_SignedTitle" : "Encrypted_Title");
        EncryptionMessage = (kind, file) switch
        {
            (MailEncryption.None, _) => string.Empty,
            (MailEncryption.OpenPgp, null) => _strings.Get("Encrypted_OpenPgpInline"),
            (MailEncryption.OpenPgp, _) => _strings.Format("Encrypted_OpenPgp", file),
            (MailEncryption.SmimeSigned, _) => _strings.Format("Encrypted_SmimeSigned", file ?? "smime.p7m"),
            _ => _strings.Format("Encrypted_Smime", file ?? "smime.p7m"),
        };
        IsEncrypted = kind != MailEncryption.None;
    }

    /// <summary>« Chercher sur keys.openpgp.org » / « Réessayer » : la clé inconnue est demandée au serveur de clés.</summary>
    [RelayCommand]
    public Task LookUpKeyAsync() =>
        Content is { IsPgpSigned: true } content && _loading is { } loading
            ? CheckSignatureAsync(content, useKeyServer: true, loading.Token)
            : Task.CompletedTask;

    private async Task CheckSignatureAsync(MessageContent content, bool useKeyServer, CancellationToken cancellationToken)
    {
        HasSignature = true;
        Signature = null;
        SignatureLevel = SignatureLevel.Checking;
        SignatureTitle = _strings.Get("Signature_Title");
        SignatureMessage = _strings.Get("Signature_Checking");
        CanLookUpKey = false;
        try
        {
            var report = await _signatures!.CheckAsync(content, useKeyServer, cancellationToken);
            if (!cancellationToken.IsCancellationRequested && ReferenceEquals(Content, content))
            {
                ShowSignature(report, content);
            }
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            // Autre mail ouvert entre-temps.
        }
    }

    private void ShowSignature(SignatureReport report, MessageContent content)
    {
        var server = _signatures?.KeyServerName ?? string.Empty;
        var who = report.SignerUserId ?? _strings.Get("Signature_NoIdentity");
        var fingerprint = report.DisplayFingerprint;
        (SignatureLevel, SignatureTitle, SignatureMessage) = report.State switch
        {
            SignatureState.Valid => (SignatureLevel.Good, _strings.Get("Signature_ValidTitle"), _strings.Format(
                report.Source switch
                {
                    SignatureKeySource.OwnKey => "Signature_ValidOwn",
                    SignatureKeySource.Kleopatra => "Signature_ValidKleopatra",
                    _ => "Signature_ValidServer",
                },
                who,
                server,
                fingerprint)),
            SignatureState.OtherIdentity => (SignatureLevel.Warning, _strings.Get("Signature_OtherIdentityTitle"), _strings.Format("Signature_OtherIdentity", who, content.FromAddress, fingerprint)),
            SignatureState.KeyNotValid => (SignatureLevel.Warning, _strings.Get("Signature_KeyNotValidTitle"), _strings.Format("Signature_KeyNotValid", who, fingerprint)),
            SignatureState.Invalid => (SignatureLevel.Bad, _strings.Get("Signature_InvalidTitle"), _strings.Get("Signature_Invalid")),
            _ => (SignatureLevel.Warning, _strings.Get("Signature_UnknownTitle"), _strings.Format(
                report.ServerUnreachable ? "Signature_UnknownUnreachable" : report.LookedUp || server.Length == 0 ? "Signature_UnknownNotFound" : "Signature_Unknown",
                fingerprint,
                server)),
        };
        CanLookUpKey = report.State == SignatureState.UnknownKey && server.Length > 0 && (!report.LookedUp || report.ServerUnreachable);
        LookUpKeyText = report.ServerUnreachable ? _strings.Get("Signature_Retry") : _strings.Format("Signature_LookUp", server);
        Signature = report;
    }

    private void ResetSignature()
    {
        HasSignature = false;
        Signature = null;
        CanLookUpKey = false;
        SignatureMessage = string.Empty;
        SignatureTitle = string.Empty;
    }

    /// <summary>
    /// Expéditeur sûr (liste) et aucun échec d'authentification : affichage normal, images comprises. Sinon mode méfiant :
    /// bandeau, raisons de se méfier, liens trompeurs notés pour la confirmation. L'adresse du compte lui-même n'est sûre
    /// que confirmée (<see cref="IsConfirmedAsOwn"/>) : n'importe qui peut l'écrire dans « De ».
    /// </summary>
    private void EvaluateSender()
    {
        if (Content is not { } content)
        {
            ResetSender();
            return;
        }

        var address = content.FromAddress;
        var normalized = TrustedSenders.NormalizeAddress(address);
        var own = normalized is not null && _account is { } account && account.Senders.Any(s => normalized == TrustedSenders.NormalizeAddress(s.Address));
        var trusted = own ? IsConfirmedAsOwn(content) : _trusted?.IsTrusted(address) ?? false;
        var failed = content.AuthenticationFailed;
        if (trusted && !failed)
        {
            ResetSender();
            Sender = SenderStatus.Trusted;
            _imagesAllowed = true;
            return;
        }

        var warnings = MessageSafety.Analyze(content.FromName, address, content.ReplyToAddresses.Select(a => a.Address), failed, content.Links, KnownDomains());
        _deceptiveHosts = MessageSafety.DeceptiveHosts(content.Links);
        var shown = string.IsNullOrWhiteSpace(address) ? _strings.Get("Safety_NoAddress") : address;
        var lines = new List<string> { _strings.Format(own ? "Safety_OwnUnverified" : trusted ? "Safety_TrustedFailed" : "Safety_Unknown", shown) };
        lines.AddRange(warnings.Select(w => "• " + Describe(w)));
        SafetyMessage = string.Join("\n", lines);
        Sender = failed ? SenderStatus.Spoofed : own || warnings.Count > 0 ? SenderStatus.Suspicious : SenderStatus.Unknown;
        SafetyTitle = _strings.Get(Sender switch
        {
            SenderStatus.Spoofed => "Safety_SpoofedTitle",
            SenderStatus.Suspicious => "Safety_SuspiciousTitle",
            _ => "Safety_UnknownTitle",
        });

        var domain = normalized?[(normalized.LastIndexOf('@') + 1)..];
        CanTrustSender = !trusted && !failed && !own && normalized is not null && _trusted is not null;
        CanTrustDomain = CanTrustSender && TrustedSenders.CanTrustDomain(domain);
        TrustAddressText = _strings.Format("Safety_TrustAddress", normalized ?? string.Empty);
        TrustDomainText = _strings.Format("Safety_TrustDomain", domain ?? string.Empty);
    }

    /// <summary>
    /// Mail à sa propre adresse : écrit ici (Envoyés, Brouillons), ou confirmé par le serveur de réception (DMARC, DKIM ou
    /// SPF réussi, noté par lui et pas par l'expéditeur). Aucun résultat ne vaut pas réussite.
    /// </summary>
    private bool IsConfirmedAsOwn(MessageContent content)
    {
        if (_account is not { } account)
        {
            return false;
        }

        if (RoleOf(account, _folder) is FolderRole.Sent or FolderRole.Drafts)
        {
            return true;
        }

        return IsAuthenticated(content, account);
    }

    /// <summary>Expéditeur confirmé par le serveur de réception, dans un en-tête que l'expéditeur n'a pas pu écrire.</summary>
    private static bool IsAuthenticated(MessageContent content, Account account) =>
        content.Authentication == AuthenticationVerdict.Passed
        && (content.AuthenticationOnTop || KnownProviders.AlwaysNotesAuthentication(account.Imap.Host));

    private FolderRole RoleOf(Account account, string? folder) =>
        _cache?.GetFolders(account.Id).FirstOrDefault(f => f.FullName == folder)?.Role ?? FolderRole.None;

    private void ResetSender()
    {
        Sender = SenderStatus.None;
        SafetyTitle = string.Empty;
        SafetyMessage = string.Empty;
        CanTrustSender = false;
        CanTrustDomain = false;
        _deceptiveHosts = new HashSet<string>();
    }

    /// <summary>Liste des expéditeurs sûrs changée (ici ou dans les Réglages) : le mail affiché est réévalué.</summary>
    private void OnTrustChanged(object? sender, EventArgs e)
    {
        if (Content is null)
        {
            return;
        }

        var imagesBefore = _imagesAllowed;
        EvaluateSender();
        if (_imagesAllowed != imagesBefore)
        {
            Render();
        }
    }

    /// <summary>Domaines connus : un domaine qui leur ressemble sans être le même est signalé.</summary>
    private List<string> KnownDomains()
    {
        var domains = new List<string>(KnownProviders.PublicDomains);
        if (_trusted is not null)
        {
            domains.AddRange(_trusted.Domains);
            domains.AddRange(_trusted.Addresses.Select(a => a[(a.LastIndexOf('@') + 1)..]));
        }

        if (_account is { } account && MailAddressRules.TryGetDomain(account.Address, out var own))
        {
            domains.Add(own);
        }

        return domains;
    }

    private string Describe(SafetyWarning warning) => warning.Kind switch
    {
        SafetyWarningKind.AuthenticationFailed => _strings.Format("Safety_AuthenticationFailed", warning.First),
        SafetyWarningKind.NameShowsOtherAddress => _strings.Format("Safety_NameShowsOtherAddress", warning.First, warning.Second ?? string.Empty),
        SafetyWarningKind.ReplyToElsewhere => _strings.Format("Safety_ReplyToElsewhere", warning.First),
        SafetyWarningKind.LookalikeDomain => _strings.Format("Safety_LookalikeDomain", warning.First, warning.Second ?? string.Empty),
        SafetyWarningKind.InternationalDomain => _strings.Format("Safety_InternationalDomain", warning.First, warning.Second ?? string.Empty),
        SafetyWarningKind.DeceptiveLink => _strings.Format("Safety_DeceptiveLink", warning.First, warning.Second ?? string.Empty),
        SafetyWarningKind.NumericLink => _strings.Format("Safety_NumericLink", warning.First),
        _ => string.Empty,
    };

    private void Render()
    {
        if (Content is not { } content)
        {
            return;
        }

        var body = content.BodyHtml(_imagesAllowed);
        BlockedImages = body.BlockedImages;
        try
        {
            var header = ReaderPage.PrintHeader(Subject, [_strings.Format("Reader_PrintFrom", From), _strings.Format("Reader_To", To), HasCc ? _strings.Format("Reader_Cc", Cc) : null, DateText]);
            SetPage(ReaderPage.Build(_template.Html, body.Html, _imagesAllowed, _settings.Current.ReaderTextSize, header, body.HasOwnColors));
        }
        catch (InvalidOperationException ex)
        {
            // Gabarit inattendu : rien n'est affiché plutôt qu'un mail sans protection.
            _logger.LogError(ex, "Gabarit de lecture inutilisable");
            ErrorMessage = _strings.Get("Reader_TemplateError");
            SetPage(string.Empty);
        }
    }

    private void SetPage(string page)
    {
        Page = page;
        PageNumber++;
        PageChanged?.Invoke(this, EventArgs.Empty);
    }

    /// <summary>
    /// Lu / non lu ou étoile changés hors du volet de lecture (clic droit sur une sélection) : le mail affiché suit,
    /// sans rien redemander au serveur.
    /// </summary>
    public void SyncHeader(string accountId, string folder, MessageHeader header)
    {
        if (_header is not { } shown || shown.Uid != header.Uid || _account?.Id != accountId || _folder != folder)
        {
            return;
        }

        _header = shown with { IsRead = header.IsRead, IsFlagged = header.IsFlagged };
        IsRead = header.IsRead;
        IsFlagged = header.IsFlagged;
    }

    /// <param name="quiet">
    /// Marqué lu à l'ouverture, pas à la demande : sans connexion, le mail se lit quand même et reste non lu, sans erreur.
    /// </param>
    private async Task SetFlagsAsync(bool? seen, bool? flagged, bool quiet = false)
    {
        if (_account is not { } account || _folder is not { } folder || _header is not { } header)
        {
            return;
        }

        try
        {
            await _mail.SetFlagsAsync(account, folder, header.Uid, seen, flagged);
        }
        catch (MailConnectionException ex)
        {
            if (!quiet)
            {
                ErrorMessage = MailErrors.Describe(_strings, ex);
            }

            return;
        }

        if (_header?.Uid != header.Uid)
        {
            return;
        }

        var updated = header with { IsRead = seen ?? header.IsRead, IsFlagged = flagged ?? header.IsFlagged };
        _header = updated;
        IsRead = updated.IsRead;
        IsFlagged = updated.IsFlagged;
        HeaderChanged?.Invoke(this, new MessageChange(account.Id, folder, updated));
    }
}

/// <summary>Un mail dont lu / non lu ou l'étoile a changé.</summary>
public sealed record MessageChange(string AccountId, string Folder, MessageHeader Header);

/// <summary>Couleur du bandeau de la signature.</summary>
public enum SignatureLevel
{
    /// <summary>Vérification en cours (clé cherchée).</summary>
    Checking,

    /// <summary>Signature valide, clé de l'expéditeur.</summary>
    Good,

    /// <summary>Clé inconnue, autre identité, clé expirée ou révoquée.</summary>
    Warning,

    /// <summary>Signature fausse : le mail a été modifié.</summary>
    Bad,
}
