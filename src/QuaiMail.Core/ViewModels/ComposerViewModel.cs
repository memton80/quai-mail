using System.Collections.ObjectModel;
using System.Globalization;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using QuaiMail.Core.Accounts;
using QuaiMail.Core.Compose;
using QuaiMail.Core.Drafts;
using QuaiMail.Core.Localization;
using QuaiMail.Core.Mail;
using QuaiMail.Core.Outbox;
using QuaiMail.Core.Pgp;
using QuaiMail.Core.Reading;
using QuaiMail.Core.Services;

namespace QuaiMail.Core.ViewModels;

/// <summary>
/// Rédaction d'un message (nouveau, réponse, réponse à tous, transfert). Le brouillon ouvert est celui de
/// <see cref="ShellViewModel.CurrentDraft"/> : enregistré en local toutes les quelques secondes
/// (<see cref="AutoSaveAsync"/>), puis copié dans le dossier Brouillons du serveur. <b>Envoyé uniquement par
/// <see cref="SendCommand"/></b>, c'est-à-dire le bouton Envoyer : rien d'autre n'envoie de mail.
/// </summary>
public sealed partial class ComposerViewModel : ObservableObject
{
    /// <summary>Délai minimal entre deux copies du brouillon sur le serveur.</summary>
    public static readonly TimeSpan ServerSyncInterval = TimeSpan.FromSeconds(30);

    private readonly AccountStore _accounts;
    private readonly DraftStore _drafts;
    private readonly IMailService _mail;
    private readonly ShellViewModel _shell;
    private readonly IDialogService _dialogs;
    private readonly IFileDialogs _files;
    private readonly IStrings _strings;
    private readonly TimeProvider _time;
    private readonly ILogger _logger;
    private readonly PgpKeyStore? _pgp;
    private readonly OutboxStore? _outbox;
    private readonly Storage.ISettingsService? _settings;
    private readonly Contacts.ContactBook? _contacts;
    private readonly Contacts.RecipientSuggestions? _suggestions;
    private bool _loading;
    private bool _dirty;
    private bool _needsServerSync;
    private DateTimeOffset _lastServerSync = DateTimeOffset.MinValue;
    private Task? _sync;

    public ComposerViewModel(
        AccountStore accounts,
        DraftStore drafts,
        IMailService mail,
        ShellViewModel shell,
        IDialogService dialogs,
        IFileDialogs files,
        IStrings strings,
        TimeProvider? time = null,
        ILogger<ComposerViewModel>? logger = null,
        PgpKeyStore? pgp = null,
        OutboxStore? outbox = null,
        Storage.ISettingsService? settings = null,
        Contacts.ContactBook? contacts = null,
        Cache.MailCache? cache = null)
    {
        _pgp = pgp;
        _outbox = outbox;
        _settings = settings;
        _contacts = contacts;
        _suggestions = contacts is null ? null : new Contacts.RecipientSuggestions(contacts, cache);
        _accounts = accounts;
        _drafts = drafts;
        _mail = mail;
        _shell = shell;
        _dialogs = dialogs;
        _files = files;
        _strings = strings;
        _time = time ?? TimeProvider.System;
        _logger = logger ?? (ILogger)NullLogger.Instance;
        Attachments.CollectionChanged += (_, _) => HasAttachments = Attachments.Count > 0;
        QuotedTitle = string.Empty;
        To = string.Empty;
        Cc = string.Empty;
        Bcc = string.Empty;
        Subject = string.Empty;
        Body = string.Empty;
        _shell.PropertyChanged += (_, e) =>
        {
            if (e.PropertyName == nameof(ShellViewModel.CurrentDraft))
            {
                Load(_shell.CurrentDraft);
            }
            else if (e.PropertyName == nameof(ShellViewModel.IsDraftSetAside) && _shell.IsDraftSetAside)
            {
                // Mis de côté pour lire un mail : enregistré tout de suite, sans attendre le prochain enregistrement automatique.
                SaveLocal();
            }
        };
        Load(_shell.CurrentDraft);
        if (_pgp is not null)
        {
            _pgp.Changed += (_, _) => UpdateSigningKey();
        }
    }

    /// <summary>Expéditeurs possibles : chaque compte, suivi de ses alias (même identifiant interne, autre adresse).</summary>
    public ObservableCollection<Account> Accounts { get; } = [];

    public ObservableCollection<DraftAttachment> Attachments { get; } = [];

    [ObservableProperty]
    public partial bool HasAttachments { get; set; }

    public Draft? Draft { get; private set; }

    [ObservableProperty]
    public partial bool IsOpen { get; set; }

    /// <summary>Compte d'envoi (index dans <see cref="Accounts"/>).</summary>
    [ObservableProperty]
    public partial int AccountIndex { get; set; }

    [ObservableProperty]
    public partial string To { get; set; }

    [ObservableProperty]
    public partial string Cc { get; set; }

    [ObservableProperty]
    public partial string Bcc { get; set; }

    [ObservableProperty]
    public partial string Subject { get; set; }

    [ObservableProperty]
    public partial string Body { get; set; }

    /// <summary>Mail transféré avec sa mise en forme, ajouté sous le texte à l'envoi.</summary>
    [ObservableProperty]
    public partial bool HasQuoted { get; set; }

    /// <summary>« Message d'origine de Léa : … », pour savoir ce qui partira avec le texte.</summary>
    [ObservableProperty]
    public partial string QuotedTitle { get; set; }

    /// <summary>« En texte » : le mail transféré passe dans le corps, modifiable, sans sa mise en forme ni ses images.</summary>
    [RelayCommand]
    public void QuoteAsText()
    {
        if (Draft is { Quoted: { } quoted })
        {
            var text = Body.TrimEnd() + "\n\n" + ReplyBuilder.QuotedText(quoted.Header, quoted.Text);
            RemoveQuoted();
            Body = text;
            SaveLocal();
        }
    }

    /// <summary>« Retirer » : le mail transféré ne part pas (ses pièces jointes restent).</summary>
    [RelayCommand]
    public void RemoveQuoted()
    {
        if (Draft is not { Quoted: not null } draft)
        {
            return;
        }

        draft.Quoted = null;
        foreach (var image in draft.Attachments.Where(a => a.ContentId is not null && !RichText.IsOwnImage(a.ContentId)).ToList())
        {
            _drafts.RemoveAttachment(draft, image);
        }

        ShowQuoted(draft);
        MarkDirty();
        SaveLocal();
    }

    private void ShowQuoted(Draft? draft)
    {
        HasCalendar = draft?.Calendar is not null;
        HasQuoted = draft?.Quoted is not null;
        var from = draft?.Quoted?.Header.Split('\n')[0] ?? string.Empty;
        QuotedTitle = HasQuoted ? _strings.Format("Composer_Quoted", from) : string.Empty;
    }

    /// <summary>Le message porte la réponse à une invitation : dit au-dessus du texte.</summary>
    [ObservableProperty]
    public partial bool HasCalendar { get; set; }

    /// <summary>
    /// Accepter, Peut-être ou Refuser une invitation : un message prêt pour l'organisateur, avec la réponse que son agenda
    /// comprend. Rien ne part sans le bouton Envoyer.
    /// </summary>
    public async Task<bool> AnswerInvitationAsync(MessageContent original, Account account, Invitations.InvitationAnswer answer, string? folder = null)
    {
        ArgumentNullException.ThrowIfNull(original);
        ArgumentNullException.ThrowIfNull(account);
        if (original.Invitation is not { } invitation || !await CloseCurrentAsync())
        {
            return false;
        }

        // L'adresse invitée, si c'est l'une des siennes : l'agenda de l'organisateur ne connaît qu'elle.
        var invited = invitation.Invited.FirstOrDefault(account.Owns);
        var sender = account.WritingFrom(invited ?? ReplyBuilder.AliasOf(original, account));
        var (subject, body) = answer switch
        {
            Invitations.InvitationAnswer.Accepted => ("Invitation_SubjectAccepted", "Invitation_BodyAccepted"),
            Invitations.InvitationAnswer.Tentative => ("Invitation_SubjectTentative", "Invitation_BodyTentative"),
            _ => ("Invitation_SubjectDeclined", "Invitation_BodyDeclined"),
        };
        var title = invitation.Title.Length > 0 ? invitation.Title : original.Subject;
        _shell.OpenDraft(Signed(
            new Draft
            {
                AccountId = account.Id,
                From = sender.Address == account.Address ? null : sender.Address,
                Kind = DraftKind.Reply,
                To = Recipients.Format([new MimeKit.MailboxAddress(invitation.OrganizerName, invitation.OrganizerAddress)]),
                Subject = _strings.Format(subject, title),
                Body = _strings.Format(body, title),
                InReplyTo = original.MessageId,
                References = ReplyBuilder.Thread(original),
                Origin = folder is null ? null : new DraftOrigin(account.Id, folder, original.Uid),
                Calendar = invitation.Answer(answer, sender.Address, sender.DisplayName, _time.GetUtcNow()),
            },
            account));
        MarkDirty();
        SaveLocal();
        return true;
    }

    /// <summary>Destinataires proposés pour ce champ (À, Cc ou Cci) pendant la frappe.</summary>
    public IReadOnlyList<Contacts.RecipientSuggestion> SuggestRecipients(string? field) => _suggestions?.For(field) ?? [];

    /// <summary>Champs Cc et Cci affichés.</summary>
    [ObservableProperty]
    public partial bool ShowCopies { get; set; }

    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(SendCommand))]
    public partial bool IsSending { get; set; }

    /// <summary>Signer ce message avec OpenPGP (clé de l'adresse d'envoi).</summary>
    [ObservableProperty]
    public partial bool Sign { get; set; }

    /// <summary>Clé OpenPGP de l'adresse d'envoi, s'il y en a une (importée dans les réglages).</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(CanSign))]
    [NotifyPropertyChangedFor(nameof(SignTooltip))]
    public partial PgpKeyInfo? SigningKey { get; set; }

    public bool CanSign => SigningKey is not null;

    /// <summary>Bulle du bouton Signer : quelle clé signe, ou comment en ajouter une.</summary>
    public string SignTooltip => SigningKey is { } key
        ? _strings.Format("Composer_SignWith", key.UserId, key.DisplayFingerprint)
        : _strings.Get("Composer_SignNoKey");

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasError))]
    public partial string? ErrorMessage { get; set; }

    public bool HasError => ErrorMessage is not null;

    /// <summary>« Brouillon enregistré à 10:42 » (et dans Brouillons sur le serveur).</summary>
    [ObservableProperty]
    public partial string? Status { get; set; }

    /// <summary>Dernier envoi réussi, pour le bandeau de confirmation de la fenêtre.</summary>
    [ObservableProperty]
    public partial string? SentMessage { get; set; }

    /// <summary>Bandeau « Mail envoyé » affiché (le fermer l'efface).</summary>
    [ObservableProperty]
    public partial bool ShowSent { get; set; }

    /// <summary>Nouveau message, depuis ce compte (sinon le premier).</summary>
    public async Task<bool> NewAsync(string? accountId)
    {
        if (!await CloseCurrentAsync())
        {
            return false;
        }

        var account = _accounts.Find(accountId) ?? _accounts.All.FirstOrDefault();
        _shell.OpenDraft(Signed(new Draft { AccountId = account?.Id }, account));
        return true;
    }

    /// <summary>Signature du compte dans un message tout juste préparé.</summary>
    private static Draft Signed(Draft draft, Account? account)
    {
        draft.Body = SignatureBlock.Add(draft.Body, account?.Signature);
        draft.Signature = account?.Signature;
        return draft;
    }

    /// <summary>Un message vient d'être fermé (envoyé, gardé, supprimé), copie du serveur comprise : les listes de brouillons suivent.</summary>
    public event EventHandler? Closed;

    /// <summary>Un message est entré dans la boîte d'envoi, ou en a été repris.</summary>
    public event EventHandler? QueueChanged;

    /// <summary>
    /// Reprend un brouillon gardé sur cet ordinateur, ou un message de la boîte d'envoi (le message ouvert est d'abord
    /// proposé à « Garder »).
    /// </summary>
    /// <returns><c>false</c> si l'utilisateur garde le message ouvert, si le brouillon n'existe plus, ou s'il est en train de partir.</returns>
    public async Task<bool> ResumeAsync(string draftId)
    {
        if (Draft?.Id == draftId)
        {
            _shell.ResumeDraft();
            return true;
        }

        if (!await CloseCurrentAsync() || _drafts.Load(draftId) is not { } draft || !TakeBack(draft))
        {
            return false;
        }

        _shell.OpenDraft(draft);
        return true;
    }

    /// <summary>
    /// Message de la boîte d'envoi repris dans la rédaction : retiré de la boîte d'envoi d'abord, il ne partira pas sans un
    /// nouveau clic sur Envoyer. Refusé s'il est en train d'être remis au serveur.
    /// </summary>
    private bool TakeBack(Draft draft)
    {
        if (!draft.IsQueued)
        {
            return true;
        }

        if (_outbox?.Load(draft.Id) is { State: OutboxState.Sending })
        {
            return false;
        }

        _outbox?.Remove(draft.Id);
        draft.IsQueued = false;
        _drafts.Save(draft);
        QueueChanged?.Invoke(this, EventArgs.Empty);
        return true;
    }

    /// <summary>
    /// Reprend un mail du dossier Brouillons : le brouillon gardé ici s'il en est la copie, sinon celui du serveur (écrit
    /// ailleurs), enregistré aussitôt sur cet ordinateur.
    /// </summary>
    public async Task<bool> ResumeFromServerAsync(Account account, string folder, uint uid)
    {
        ArgumentNullException.ThrowIfNull(account);
        bool IsOpen() => Draft is { } open && open.AccountId == account.Id && open.ServerFolder == folder && open.ServerUid == uid;
        if (IsOpen())
        {
            _shell.ResumeDraft();
            return true;
        }

        var kept = _drafts.FindByServerCopy(account.Id, folder, uid);
        Draft draft;
        try
        {
            draft = kept ?? await DraftImporter.FromMessageAsync(await _mail.GetMessageAsync(account, folder, uid), account, folder, _drafts);
        }
        catch (Exception ex) when (ex is MailConnectionException or IOException or UnauthorizedAccessException)
        {
            _logger.LogWarning("Brouillon du serveur non repris ({Error})", ex.GetType().Name);
            await _dialogs.ShowErrorAsync(
                _strings.Get("Draft_ResumeFailedTitle"),
                ex is MailConnectionException mail ? MailErrors.Describe(_strings, mail) : _strings.Get("Draft_SaveFailedMessage"));
            return false;
        }

        if (!await CloseCurrentAsync())
        {
            if (kept is null)
            {
                // Pas repris finalement : ses pièces jointes copiées ne restent pas.
                _drafts.Delete(draft.Id);
            }

            return false;
        }

        if (!TakeBack(draft))
        {
            return false;
        }

        _shell.OpenDraft(draft);
        MarkDirty();
        SaveLocal();
        _needsServerSync = false;
        return true;
    }

    /// <summary>Lien mailto: (Quai Mail choisi pour les liens mail) : un brouillon prérempli, jamais envoyé tout seul.</summary>
    public async Task<bool> NewFromLinkAsync(MailtoLink link, string? accountId)
    {
        if (!await CloseCurrentAsync())
        {
            return false;
        }

        var account = _accounts.Find(accountId) ?? _accounts.All.FirstOrDefault();
        _shell.OpenDraft(Signed(link.ToDraft(account?.Id), account));
        MarkDirty();
        SaveLocal();
        return true;
    }

    /// <summary>Réponse (ou réponse à tous) au mail lu.</summary>
    /// <param name="folder">Dossier du mail, pour le marquer « répondu » quand la réponse partira.</param>
    public async Task<bool> ReplyAsync(MessageContent original, Account account, bool all, string? folder = null)
    {
        if (!await CloseCurrentAsync())
        {
            return false;
        }

        var draft = Signed(ReplyBuilder.Reply(original, account, all), account);
        draft.Origin = folder is null ? null : new DraftOrigin(account.Id, folder, original.Uid);
        _shell.OpenDraft(draft);
        MarkDirty();
        SaveLocal();
        return true;
    }

    /// <summary>Transfert du mail lu, pièces jointes comprises (copiées dans le brouillon).</summary>
    /// <param name="folder">Dossier du mail, pour le marquer « transféré » quand le message partira.</param>
    public async Task<bool> ForwardAsync(MessageContent original, Account account, string? folder = null)
    {
        if (!await CloseCurrentAsync())
        {
            return false;
        }

        var draft = Signed(ReplyBuilder.Forward(original, account), account);
        draft.Origin = folder is null ? null : new DraftOrigin(account.Id, folder, original.Uid);
        foreach (var attachment in original.Attachments)
        {
            await _drafts.AddAttachmentAsync(draft, attachment.FileName, (stream, ct) => original.WriteAttachmentAsync(attachment.Index, stream, ct));
        }

        // Images montrées dans le corps : elles suivent, sous leur identifiant d'origine.
        if (draft.Quoted is { } quoted)
        {
            var shown = MessageParts.ReferencedImages(quoted.Html);
            foreach (var id in original.ContentIds.Where(id => shown.Contains(MessageParts.TrimId(id))))
            {
                if (await original.GetImageAsync(id) is { } image)
                {
                    await _drafts.AddAttachmentAsync(draft, AttachmentRules.AttachmentFileName("image", image.ContentType), (stream, ct) => stream.WriteAsync(image.Data, ct).AsTask(), contentId: id);
                }
            }
        }

        _shell.OpenDraft(draft);
        MarkDirty();
        SaveLocal();
        return true;
    }

    /// <summary>
    /// Appelé toutes les quelques secondes par la fenêtre : enregistrement local s'il y a du nouveau, puis copie sur le
    /// serveur au plus toutes les <see cref="ServerSyncInterval"/>.
    /// </summary>
    public async Task AutoSaveAsync()
    {
        if (IsSending || _sync is { IsCompleted: false })
        {
            return;
        }

        SaveLocal();
        if (_needsServerSync && _time.GetUtcNow() - _lastServerSync >= ServerSyncInterval)
        {
            await SyncServerAsync();
        }
    }

    /// <summary>Enregistre le brouillon sur cet ordinateur (s'il a changé).</summary>
    public void SaveLocal()
    {
        if (Draft is not { } draft || !_dirty || draft.IsEmpty)
        {
            return;
        }

        try
        {
            _drafts.Save(draft);
            _dirty = false;
            _needsServerSync = true;
            Status = _strings.Format("Composer_SavedLocal", Clock());
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            _logger.LogWarning("Brouillon {Id} non enregistré ({Error})", draft.Id, ex.GetType().Name);
            Status = _strings.Get("Composer_SaveFailed");
        }
    }

    /// <summary>Copie le brouillon dans le dossier Brouillons du serveur (remplace la copie précédente).</summary>
    public Task SyncServerAsync()
    {
        // Une seule copie à la fois : l'envoi et la fermeture attendent celle en cours.
        if (_sync is { IsCompleted: false } running)
        {
            return running;
        }

        _sync = SyncServerCoreAsync();
        return _sync;
    }

    private async Task SyncServerCoreAsync()
    {
        if (Draft is not { } draft || draft.IsEmpty || _accounts.Find(draft.AccountId) is not { } account)
        {
            return;
        }

        _lastServerSync = _time.GetUtcNow();
        try
        {
            var message = MessageComposer.Build(account.WritingFrom(draft.From), draft, _drafts, forSending: false);
            var previous = draft.ServerFolder is { } folder ? new ServerCopy(folder, draft.ServerUid) : null;
            var copy = await _mail.SaveDraftAsync(account, message, previous);
            if (Draft?.Id != draft.Id)
            {
                return;
            }

            draft.ServerFolder = copy?.Folder;
            draft.ServerUid = copy?.Uid;
            _drafts.Save(draft);
            _needsServerSync = false;
            Status = copy is null ? _strings.Format("Composer_SavedLocal", Clock()) : _strings.Format("Composer_SavedServer", Clock());
        }
        catch (MailConnectionException ex)
        {
            // Hors connexion : le brouillon reste en local, la copie sera refaite plus tard.
            _logger.LogInformation("Brouillon {Id} non copié sur le serveur ({Error})", draft.Id, ex.Error);
            Status = _strings.Format("Composer_SavedLocalOnly", Clock());
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            _logger.LogWarning("Brouillon {Id} : copie serveur interrompue ({Error})", draft.Id, ex.GetType().Name);
        }
    }

    /// <summary>
    /// <b>Le seul chemin d'envoi</b> (bouton Envoyer) : destinataires vérifiés, envoi SMTP, copie dans Envoyés, puis le
    /// brouillon est retiré (local et serveur). Serveur injoignable : le message, déjà prêt et signé, passe dans la boîte
    /// d'envoi et partira dès qu'il répondra. Tout autre échec laisse le brouillon ouvert : rien n'est perdu.
    /// </summary>
    [RelayCommand(CanExecute = nameof(CanSend))]
    public async Task SendAsync()
    {
        if (await PrepareAsync() is not { } ready)
        {
            return;
        }

        var (draft, account, message) = ready;
        if (_outbox is not null && _settings?.Current.UndoSendSeconds is > 0 and var delay)
        {
            // Le message attend quelques secondes dans la boîte d'envoi : « Annuler » le rend.
            await QueueAsync(draft, message, OutboxReason.Undo, _time.GetUtcNow() + TimeSpan.FromSeconds(delay), notice: null);
            return;
        }

        IsSending = true;
        SendOutcome outcome;
        try
        {
            outcome = await _mail.SendAsync(account, message);
        }
        catch (MailConnectionException ex) when (_outbox is not null && ex.IsUnreachable)
        {
            await QueueAsync(draft, message, OutboxReason.Offline, _time.GetUtcNow() + TimeSpan.FromSeconds(30), _strings.Get("Composer_Queued"));
            return;
        }
        catch (MailConnectionException ex)
        {
            ErrorMessage = ex.MayHaveBeenSent ? _strings.Get("Composer_MayHaveBeenSent") : MailErrors.Describe(_strings, ex);
            return;
        }
        finally
        {
            IsSending = false;
        }

        _logger.LogInformation("Brouillon {Id} envoyé", draft.Id);
        await ForgetSentAsync(account, draft);
        ShowSentNotice(outcome);
        _shell.CurrentDraft = null;
        Closed?.Invoke(this, EventArgs.Empty);
    }

    /// <summary>
    /// « Envoyer plus tard » : le même geste et les mêmes vérifications qu'Envoyer, mais le message attend ce moment dans la
    /// boîte d'envoi. Quai Mail doit être ouvert ; sinon il part à sa prochaine ouverture (c'est dit).
    /// </summary>
    /// <returns><c>false</c> si le message reste ouvert.</returns>
    public async Task<bool> SendLaterAsync(DateTimeOffset at)
    {
        if (_outbox is null || !CanSend())
        {
            return false;
        }

        if (at <= _time.GetUtcNow())
        {
            ErrorMessage = _strings.Get("Composer_ScheduledPast");
            return false;
        }

        if (await PrepareAsync() is not var (draft, _, message))
        {
            return false;
        }

        await QueueAsync(draft, message, OutboxReason.Scheduled, at, _strings.Format("Composer_Scheduled", at.ToLocalTime().ToString("f", CultureInfo.CurrentCulture)));
        return !IsOpen;
    }

    /// <summary>Message prêt à partir : destinataires vérifiés, oublis signalés, signé s'il doit l'être ; <c>null</c> s'il reste ouvert.</summary>
    private async Task<(Draft Draft, Account Account, MimeKit.MimeMessage Message)?> PrepareAsync()
    {
        if (Draft is not { } draft)
        {
            return null;
        }

        ErrorMessage = null;
        MarkDirty();
        SaveLocal();
        if (_sync is { } pending)
        {
            await pending;
        }

        if (_accounts.Find(draft.AccountId) is not { } account)
        {
            ErrorMessage = _strings.Get("Composer_NoAccount");
            return null;
        }

        MimeKit.MimeMessage message;
        try
        {
            message = MessageComposer.Build(account.WritingFrom(draft.From), draft, _drafts, forSending: true);
        }
        catch (InvalidRecipientsException ex)
        {
            ErrorMessage = ex.Invalid.Count == 0
                ? _strings.Get("Composer_NoRecipient")
                : _strings.Format("Composer_InvalidRecipients", string.Join(", ", ex.Invalid));
            return null;
        }

        if (!await ConfirmOmissionsAsync(draft) || (Sign && !await SignAsync(message)))
        {
            return null;
        }

        if (_settings?.Current.RememberRecipients != false)
        {
            _contacts?.Remember(message.To.Mailboxes.Concat(message.Cc.Mailboxes).Concat(message.Bcc.Mailboxes));
        }

        return (draft, account, message);
    }

    /// <summary>Pas d'objet, ou une pièce jointe annoncée mais absente : une seule question, « Annuler » n'envoie rien.</summary>
    private async Task<bool> ConfirmOmissionsAsync(Draft draft)
    {
        var omissions = new List<string>();
        if (string.IsNullOrWhiteSpace(draft.Subject))
        {
            omissions.Add(_strings.Get("Composer_WarnNoSubject"));
        }

        if (draft.Attachments.All(a => a.ContentId is not null && !RichText.IsOwnImage(a.ContentId)) && SendChecks.MentionsAttachment(draft.Subject, draft.Body))
        {
            omissions.Add(_strings.Get("Composer_WarnNoAttachment"));
        }

        return omissions.Count == 0
            || await _dialogs.ConfirmAsync(_strings.Get("Composer_WarnTitle"), string.Join("\n", omissions), _strings.Get("Composer_SendAnyway"), isDestructive: true);
    }

    /// <summary>Le message prêt à partir passe dans la boîte d'envoi, et la rédaction se ferme.</summary>
    private async Task QueueAsync(Draft draft, MimeKit.MimeMessage message, OutboxReason reason, DateTimeOffset sendAt, string? notice)
    {
        try
        {
            await _outbox!.AddAsync(
                new OutboxMessage
                {
                    Id = draft.Id,
                    AccountId = draft.AccountId,
                    Subject = draft.Subject,
                    To = string.Join(", ", new[] { draft.To, draft.Cc, draft.Bcc }.Where(r => !string.IsNullOrWhiteSpace(r)).Select(r => r.Trim())),
                    Reason = reason,
                    QueuedAt = _time.GetUtcNow(),
                    SendAt = sendAt,
                },
                message);
            draft.IsQueued = true;
            _drafts.Save(draft);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // Rien ne doit partir d'un message resté ouvert.
            _logger.LogWarning("Message {Id} non gardé dans la boîte d'envoi ({Error})", draft.Id, ex.GetType().Name);
            _outbox!.Remove(draft.Id);
            draft.IsQueued = false;
            ErrorMessage = _strings.Get("Composer_QueueFailed");
            return;
        }

        _logger.LogInformation("Message {Id} gardé dans la boîte d'envoi", draft.Id);
        SentMessage = notice;
        _shell.CurrentDraft = null;
        QueueChanged?.Invoke(this, EventArgs.Empty);
        Closed?.Invoke(this, EventArgs.Empty);
    }

    /// <summary>« Mail envoyé », et si sa copie n'a pas pu être rangée dans Envoyés.</summary>
    internal void ShowSentNotice(SendOutcome outcome)
    {
        SentMessage = null;
        SentMessage = _strings.Get(outcome.SentCopy is null && !outcome.ServerKeepsCopy ? "Composer_SentNoCopy" : "Composer_Sent");
    }

    /// <summary>Message parti de la boîte d'envoi : son brouillon ne sert plus.</summary>
    internal Task ForgetSentAsync(Account account, string draftId) =>
        _drafts.Load(draftId) is { } draft ? ForgetSentAsync(account, draft) : Task.CompletedTask;

    /// <summary>Le mail d'origine vient d'être marqué « répondu » ou « transféré » : la liste suit.</summary>
    public event EventHandler<AnsweredMail>? OriginalAnswered;

    /// <summary>Réponse ou transfert parti : le mail d'origine le dit, sur le serveur. Un confort : un échec ne se montre pas.</summary>
    private async Task MarkOriginalAsync(Draft draft)
    {
        if (draft.Origin is not { } origin || _accounts.Find(origin.AccountId) is not { } account)
        {
            return;
        }

        var answered = new AnsweredMail(account.Id, origin.Folder, origin.Uid, draft.Kind == DraftKind.Forward);
        try
        {
            await _mail.MarkAnsweredAsync(account, answered.Folder, answered.Uid, answered.Forwarded);
        }
        catch (MailConnectionException ex)
        {
            _logger.LogInformation("Mail d'origine non marqué ({Error})", ex.Error);
            return;
        }

        OriginalAnswered?.Invoke(this, answered);
    }

    /// <summary>Message parti : son brouillon est effacé, sur le serveur et sur cet ordinateur.</summary>
    private async Task ForgetSentAsync(Account account, Draft draft)
    {
        await MarkOriginalAsync(draft);
        await DeleteServerCopyAsync(account, draft);
        try
        {
            _drafts.Delete(draft.Id);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            _logger.LogWarning("Brouillon {Id} envoyé mais non effacé ({Error})", draft.Id, ex.GetType().Name);
        }
    }

    /// <summary>
    /// Fermer le message : « Garder ce brouillon ? » (Garder : en local et dans Brouillons ; Supprimer : effacé partout ;
    /// Annuler : il reste ouvert).
    /// </summary>
    [RelayCommand]
    public async Task CloseAsync() => await CloseCurrentAsync();

    /// <summary>Joindre des fichiers (copiés dans le brouillon).</summary>
    [RelayCommand]
    public async Task AttachAsync()
    {
        if (Draft is not null)
        {
            await AttachFilesAsync(await _files.PickFilesToAttachAsync());
        }
    }

    /// <summary>Joint ces fichiers (choisis, ou déposés sur le message). Un dossier ne se joint pas : c'est dit.</summary>
    public async Task AttachFilesAsync(IEnumerable<string> paths)
    {
        ArgumentNullException.ThrowIfNull(paths);
        if (Draft is not { } draft)
        {
            return;
        }

        foreach (var path in paths)
        {
            if (Directory.Exists(path))
            {
                ErrorMessage = _strings.Format("Composer_AttachFolder", Path.GetFileName(path.TrimEnd('/', '\\')));
                continue;
            }

            try
            {
                var attachment = await _drafts.AddAttachmentAsync(draft, Path.GetFileName(path), async (stream, ct) =>
                {
                    await using var source = File.OpenRead(path);
                    await source.CopyToAsync(stream, ct);
                });
                Attachments.Add(attachment);
                MarkDirty();
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                _logger.LogWarning("Fichier non joint ({Error})", ex.GetType().Name);
                ErrorMessage = _strings.Format("Composer_AttachFailed", Path.GetFileName(path));
            }
        }

        SaveLocal();
    }

    public void RemoveAttachment(DraftAttachment attachment)
    {
        if (Draft is not { } draft)
        {
            return;
        }

        _drafts.RemoveAttachment(draft, attachment);
        Attachments.Remove(attachment);
        MarkDirty();
        SaveLocal();
    }

    partial void OnSentMessageChanged(string? value) => ShowSent = value is not null;

    partial void OnShowSentChanged(bool value)
    {
        if (!value)
        {
            SentMessage = null;
        }
    }

    partial void OnAccountIndexChanged(int value)
    {
        if (!_loading && Draft is { } draft && value >= 0 && value < Accounts.Count)
        {
            var signature = Accounts[value].Signature;
            draft.AccountId = Accounts[value].Id;
            draft.From = _accounts.Find(draft.AccountId)?.Address == Accounts[value].Address ? null : Accounts[value].Address;
            Body = SignatureBlock.Change(draft.Body, draft.Signature, signature);
            draft.Signature = signature;
            MarkDirty();
            UpdateSigningKey();
        }
    }

    partial void OnSignChanged(bool value) => Edit(d => d.Sign = value);

    /// <summary>
    /// Signature OpenPGP du message prêt à partir : phrase de passe déjà donnée pendant la session, sinon demandée
    /// (trois essais). Annuler n'envoie rien et laisse le brouillon ouvert.
    /// </summary>
    private async Task<bool> SignAsync(MimeKit.MimeMessage message)
    {
        if (_pgp is null || SigningKey is not { } key)
        {
            ErrorMessage = _strings.Get("Composer_SignNoKey");
            return false;
        }

        var passphrase = key.NeedsPassphrase ? _pgp.RememberedPassphrase(key.Fingerprint) : null;
        for (var attempt = 0; attempt < 3; attempt++)
        {
            if (key.NeedsPassphrase && passphrase is null)
            {
                passphrase = await _dialogs.AskPassphraseAsync(_strings.Format("Composer_SignWith", key.UserId, key.DisplayFingerprint), retry: attempt > 0);
                if (passphrase is null)
                {
                    return false;
                }
            }

            try
            {
                _pgp.Sign(message, key, passphrase, _time.GetUtcNow());
                _logger.LogInformation("Message signé (OpenPGP)");
                return true;
            }
            catch (PgpKeyException ex) when (ex.Error == PgpError.WrongPassphrase)
            {
                passphrase = null;
            }
            catch (PgpKeyException ex)
            {
                ErrorMessage = _strings.Get("PgpError_" + ex.Error);
                return false;
            }
        }

        ErrorMessage = _strings.Get("PgpError_WrongPassphrase");
        return false;
    }

    /// <summary>Clé de l'adresse d'envoi ; sans choix explicite dans ce brouillon, signer dès qu'une clé existe.</summary>
    private void UpdateSigningKey()
    {
        var account = AccountIndex >= 0 && AccountIndex < Accounts.Count ? Accounts[AccountIndex] : null;
        SigningKey = account is null ? null : _pgp?.FindForAddress(account.Address, _time.GetUtcNow());
        var wasLoading = _loading;
        _loading = true;
        try
        {
            Sign = CanSign && (Draft?.Sign ?? true);
        }
        finally
        {
            _loading = wasLoading;
        }
    }

    partial void OnToChanged(string value) => Edit(d => d.To = value);

    partial void OnCcChanged(string value) => Edit(d => d.Cc = value);

    partial void OnBccChanged(string value) => Edit(d => d.Bcc = value);

    partial void OnSubjectChanged(string value) => Edit(d => d.Subject = value);

    partial void OnBodyChanged(string value)
    {
        var text = MessageComposer.Normalize(value);
        Edit(d => d.Body = text);
        if (!_typing && !_loading)
        {
            Replace(Content.WithPlainText(text));
        }
    }

    private bool _typing;

    /// <summary>Texte du message avec sa mise en forme ; <see cref="Body"/> en est toujours la version texte.</summary>
    public RichText Content { get; private set; } = RichText.Empty;

    /// <summary>Le texte a changé ailleurs que dans la zone de saisie (brouillon ouvert, signature d'un autre compte…).</summary>
    public event EventHandler? ContentReplaced;

    private void Replace(RichText content)
    {
        Content = content;
        Edit(d => d.BodyHtml = content.IsPlain ? null : content.ToHtml());
        ContentReplaced?.Invoke(this, EventArgs.Empty);
    }

    /// <summary>L'utilisateur vient d'écrire ou de mettre en forme dans la zone de saisie.</summary>
    public void Type(RichText content)
    {
        ArgumentNullException.ThrowIfNull(content);
        if (_loading || content.ToHtml() == Content.ToHtml())
        {
            return;
        }

        _typing = true;
        try
        {
            Content = content;
            Edit(d => d.BodyHtml = content.IsPlain ? null : content.ToHtml());
            Body = content.ToPlainText();
        }
        finally
        {
            _typing = false;
        }
    }

    /// <summary>Copie une image dans le brouillon, pour la placer dans le texte.</summary>
    /// <returns>Son identifiant et le fichier copié ; <c>null</c> si elle n'a pas pu l'être (dit à l'écran).</returns>
    public async Task<(string Id, string Path)?> AddImageAsync(string fileName, Func<Stream, CancellationToken, Task> write)
    {
        if (Draft is not { } draft)
        {
            return null;
        }

        var id = RichText.NewImageId();
        try
        {
            var image = await _drafts.AddAttachmentAsync(draft, fileName, write, contentId: id);
            MarkDirty();
            return (id, _drafts.AttachmentPath(draft, image)!);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            _logger.LogWarning("Image non ajoutée au texte ({Error})", ex.GetType().Name);
            ErrorMessage = _strings.Format("Composer_AttachFailed", fileName);
            return null;
        }
    }

    /// <summary>Fichier d'une image du texte, <c>null</c> si elle n'est plus dans le brouillon.</summary>
    public string? ImagePath(string contentId) =>
        Draft is { } draft && draft.Attachments.FirstOrDefault(a => a.ContentId == contentId) is { } image && _drafts.AttachmentPath(draft, image) is { } path && File.Exists(path) ? path : null;

    private bool CanSend() => !IsSending;

    private void Edit(Action<Draft> change)
    {
        if (_loading || Draft is not { } draft)
        {
            return;
        }

        change(draft);
        MarkDirty();
    }

    private void MarkDirty() => _dirty = true;

    /// <summary>Ferme le brouillon ouvert (question « Garder ce brouillon ? ») ; <c>false</c> si l'utilisateur annule.</summary>
    private async Task<bool> CloseCurrentAsync()
    {
        if (Draft is not { } draft)
        {
            return true;
        }

        SaveLocal();
        if (_sync is { } pending)
        {
            await pending;
        }

        var account = _accounts.Find(draft.AccountId);
        var copy = draft.ServerFolder;
        if (!await _shell.ConfirmCloseDraftAsync())
        {
            return false;
        }

        if (_shell.CurrentDraft is null)
        {
            // Supprimé (ou vide) : la copie du serveur part aussi.
            if (account is not null && copy is not null)
            {
                await DeleteServerCopyAsync(account, draft);
            }
        }
        else
        {
            // Gardé : aussi dans Brouillons du serveur, puis fermé.
            _needsServerSync = true;
            await SyncServerAsync();
            _shell.CurrentDraft = null;
        }

        Closed?.Invoke(this, EventArgs.Empty);
        return true;
    }

    private async Task DeleteServerCopyAsync(Account account, Draft draft)
    {
        if (draft.ServerFolder is not { } folder)
        {
            return;
        }

        try
        {
            await _mail.DeleteDraftAsync(account, new ServerCopy(folder, draft.ServerUid));
        }
        catch (MailConnectionException ex)
        {
            _logger.LogInformation("Copie serveur du brouillon {Id} non retirée ({Error})", draft.Id, ex.Error);
        }
    }

    private void Load(Draft? draft)
    {
        _loading = true;
        try
        {
            Draft = draft;
            IsOpen = draft is not null;
            ErrorMessage = null;
            Accounts.Clear();
            foreach (var sender in _accounts.All.SelectMany(a => a.Senders))
            {
                Accounts.Add(sender);
            }

            Attachments.Clear();
            if (draft is null)
            {
                To = Cc = Bcc = Subject = Body = string.Empty;
                Replace(RichText.Empty);
                SigningKey = null;
                Sign = false;
                ShowQuoted(null);
                Status = null;
                _dirty = false;
                _needsServerSync = false;
                return;
            }

            if (draft.AccountId is null && Accounts.Count > 0)
            {
                draft.AccountId = Accounts[0].Id;
            }

            var senders = Accounts.ToList();
            var index = senders.FindIndex(a => a.Id == draft.AccountId && string.Equals(a.Address, draft.From, StringComparison.OrdinalIgnoreCase));
            AccountIndex = Math.Max(0, index >= 0 ? index : senders.FindIndex(a => a.Id == draft.AccountId));
            To = draft.To;
            Cc = draft.Cc;
            Bcc = draft.Bcc;
            Subject = draft.Subject;
            Body = draft.Body;
            Replace(draft.BodyHtml is { } html ? RichText.FromHtml(html) : RichText.FromPlainText(draft.Body));
            ShowCopies = !string.IsNullOrEmpty(draft.Cc) || !string.IsNullOrEmpty(draft.Bcc);
            foreach (var attachment in draft.Attachments.Where(a => a.ContentId is null))
            {
                Attachments.Add(attachment);
            }

            ShowQuoted(draft);
            UpdateSigningKey();
            Status = null;
            _dirty = false;
            _lastServerSync = DateTimeOffset.MinValue;
        }
        finally
        {
            _loading = false;
        }
    }

    private string Clock() => _time.GetLocalNow().ToString("t", CultureInfo.CurrentCulture);
}
