using System.Collections.Concurrent;
using System.Net.Security;
using System.Net.Sockets;
using System.Security.Cryptography.X509Certificates;
using MailKit;
using MailKit.Net.Imap;
using MailKit.Net.Smtp;
using MailKit.Security;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using QuaiMail.Core.Accounts;
using QuaiMail.Core.Accounts.OAuth;
using QuaiMail.Core.Reading;

namespace QuaiMail.Core.Mail;

/// <summary>
/// IMAP et SMTP par MailKit. Une connexion IMAP est gardée ouverte par compte (une opération à la fois). Certificats
/// TLS toujours vérifiés par Windows (chaîne, nom, révocation) : aucune exception silencieuse. Journaux : serveur et
/// type d'erreur seulement, jamais d'identifiant, de mot de passe, d'objet ni d'adresse de correspondant.
/// </summary>
public sealed class MailKitMailService : IMailService, IAsyncDisposable
{
    private static readonly TimeSpan DefaultTimeout = TimeSpan.FromSeconds(30);

    private readonly ICredentialStore _credentials;
    private readonly AccessTokens? _tokens;
    private readonly ILogger _logger;
    private readonly RemoteCertificateValidationCallback _certificateValidation;
    private readonly ConcurrentDictionary<string, Session> _sessions = new();

    /// <summary>Mails marqués \\Deleted par Quai Mail et pas encore effacés (serveur sans UIDPLUS), par compte et dossier.</summary>
    private readonly ConcurrentDictionary<(string Account, string Folder), HashSet<uint>> _marked = new();

    /// <summary>Comptes dont le serveur décrit mal la structure des mails : lus sans elle (pas de trombone, mais une liste).</summary>
    private readonly ConcurrentDictionary<string, bool> _withoutStructure = new();

    /// <summary>Au plus ces mails, les plus récents, sont examinés pour trouver ceux qui ont une pièce jointe.</summary>
    private const int MaxExamined = 2000;

    public MailKitMailService(ICredentialStore credentials, ILogger<MailKitMailService>? logger = null, AccessTokens? tokens = null)
        : this(credentials, logger, null, tokens)
    {
    }

    /// <param name="certificateValidation">
    /// Tests seulement (certificat de test épinglé) ; par défaut, un certificat n'est accepté que si Windows ne lui
    /// trouve aucun défaut.
    /// </param>
    internal MailKitMailService(ICredentialStore credentials, ILogger<MailKitMailService>? logger, RemoteCertificateValidationCallback? certificateValidation, AccessTokens? tokens = null)
    {
        _credentials = credentials;
        _tokens = tokens;
        _logger = logger ?? NullLogger<MailKitMailService>.Instance;
        _certificateValidation = certificateValidation ?? StrictValidation;
    }

    internal TimeSpan Timeout { get; init; } = DefaultTimeout;

    /// <summary>Validation stricte : aucune erreur de chaîne, de nom ou de révocation.</summary>
    public static bool StrictValidation(object sender, X509Certificate? certificate, X509Chain? chain, SslPolicyErrors errors) =>
        errors == SslPolicyErrors.None;

    public async Task VerifyAsync(Account account, string password, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(account);
        using (var imap = CreateImap())
        {
            await ConnectAsync(imap, account, account.Imap, "IMAP", password, cancellationToken).ConfigureAwait(false);
            await imap.DisconnectAsync(true, cancellationToken).ConfigureAwait(false);
        }

        using (var smtp = new SmtpClient { Timeout = (int)Timeout.TotalMilliseconds, ServerCertificateValidationCallback = _certificateValidation, CheckCertificateRevocation = true })
        {
            await ConnectAsync(smtp, account, account.Smtp, "SMTP", password, cancellationToken).ConfigureAwait(false);
            await smtp.DisconnectAsync(true, cancellationToken).ConfigureAwait(false);
        }

        _logger.LogInformation("Réglages vérifiés (IMAP {Imap}, SMTP {Smtp})", Describe(account.Imap), Describe(account.Smtp));
    }

    public Task<IReadOnlyList<MailFolderInfo>> GetFoldersAsync(Account account, CancellationToken cancellationToken = default) =>
        WithImapAsync(account, async (client, ct) =>
        {
            var folders = new List<MailFolderInfo>();
            var seen = new HashSet<string>(StringComparer.Ordinal);
            var namespaces = client.PersonalNamespaces.Count > 0 ? client.PersonalNamespaces : [new FolderNamespace('/', string.Empty)];
            foreach (var ns in namespaces)
            {
                var items = await client.GetFoldersAsync(ns, StatusItems.Unread | StatusItems.Count, subscribedOnly: false, ct).ConfigureAwait(false);
                foreach (var folder in items)
                {
                    if (seen.Add(folder.FullName) && !folder.Attributes.HasFlag(FolderAttributes.NonExistent))
                    {
                        folders.Add(ToInfo(folder, ns));
                    }
                }
            }

            // La boîte de réception n'est pas toujours listée dans l'espace personnel.
            if (client.Inbox is { } inbox && seen.Add(inbox.FullName))
            {
                await inbox.StatusAsync(StatusItems.Unread | StatusItems.Count, ct).ConfigureAwait(false);
                folders.Add(ToInfo(inbox, null));
            }

            return (IReadOnlyList<MailFolderInfo>)FolderOrder.Sort(SpecialFolders.Complete(folders));
        }, cancellationToken);

    public Task<MessagePage> GetMessagesAsync(Account account, string folder, int skip, int take, ReadFilter filter, CancellationToken cancellationToken = default)
    {
        ArgumentOutOfRangeException.ThrowIfNegative(skip);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(take);
        return WithImapAsync(account, async (client, ct) =>
        {
            var mailFolder = await OpenAsync(client, folder, FolderAccess.ReadOnly, ct).ConfigureAwait(false);
            try
            {
                // Un mail marqué \Deleted attend d'être effacé (serveur sans UIDPLUS, autre logiciel) : il n'est plus montré.
                var count = mailFolder.Count;
                if (filter != ReadFilter.All
                    || (count > 0 && (await mailFolder.SearchAsync(MailKit.Search.SearchQuery.Deleted, ct).ConfigureAwait(false)).Count > 0))
                {
                    return await SearchedPageAsync(account, mailFolder, skip, take, filter, ct).ConfigureAwait(false);
                }

                var last = count - 1 - skip;
                if (last < 0)
                {
                    return new MessagePage(mailFolder.UidValidity, count, []) { UidNext = mailFolder.UidNext?.Id ?? 0 };
                }

                var first = Math.Max(0, last - take + 1);
                var summaries = await FetchHeadersAsync(account, request => mailFolder.FetchAsync(first, last, request, ct)).ConfigureAwait(false);
                var headers = summaries
                    .OrderByDescending(s => s.Index)
                    .Select(ToHeader)
                    .ToList();
                return new MessagePage(mailFolder.UidValidity, count, headers) { UidNext = mailFolder.UidNext?.Id ?? 0 };
            }
            finally
            {
                await CloseAsync(client, mailFolder).ConfigureAwait(false);
            }
        }, cancellationToken);
    }

    /// <summary>
    /// Page cherchée : UID SEARCH (UNSEEN ou SEEN avec un filtre, et UNDELETED) côté serveur, du plus grand UID (le plus
    /// récent) au plus petit, puis les en-têtes de la page seulement.
    /// </summary>
    private async Task<MessagePage> SearchedPageAsync(Account account, IMailFolder mailFolder, int skip, int take, ReadFilter filter, CancellationToken cancellationToken)
    {
        var next = mailFolder.UidNext?.Id ?? 0;
        var uids = await mailFolder.SearchAsync(FilterQuery(filter), cancellationToken).ConfigureAwait(false);
        var page = uids.OrderByDescending(u => u.Id).Skip(skip).Take(take).ToList();
        if (page.Count == 0)
        {
            return new MessagePage(mailFolder.UidValidity, uids.Count, []) { UidNext = next };
        }

        var summaries = await FetchHeadersAsync(account, request => mailFolder.FetchAsync(page, request, cancellationToken)).ConfigureAwait(false);
        return new MessagePage(mailFolder.UidValidity, uids.Count, [.. summaries.Select(ToHeader).OrderByDescending(h => h.Uid)]) { UidNext = next };
    }

    private static MailKit.Search.SearchQuery FilterQuery(ReadFilter filter) => filter switch
    {
        ReadFilter.Unread => MailKit.Search.SearchQuery.NotSeen.And(MailKit.Search.SearchQuery.NotDeleted),
        ReadFilter.Read => MailKit.Search.SearchQuery.Seen.And(MailKit.Search.SearchQuery.NotDeleted),
        ReadFilter.Flagged => MailKit.Search.SearchQuery.Flagged.And(MailKit.Search.SearchQuery.NotDeleted),
        _ => MailKit.Search.SearchQuery.NotDeleted,
    };

    /// <summary>
    /// En-têtes d'une liste, avec la structure des mails (trombone) et leur conversation. Un serveur qui décrit mal un mail
    /// ferait échouer toute la liste : elle est alors redemandée, une fois pour toutes, sans la structure.
    /// </summary>
    private async Task<IList<IMessageSummary>> FetchHeadersAsync(Account account, Func<FetchRequest, Task<IList<IMessageSummary>>> fetch)
    {
        var items = MessageSummaryItems.UniqueId | MessageSummaryItems.Envelope | MessageSummaryItems.Flags | MessageSummaryItems.InternalDate | MessageSummaryItems.Size;
        try
        {
            return await fetch(new FetchRequest(_withoutStructure.ContainsKey(account.Id) ? items : items | MessageSummaryItems.BodyStructure | MessageSummaryItems.References)).ConfigureAwait(false);
        }
        catch (ImapProtocolException ex) when (_withoutStructure.TryAdd(account.Id, true))
        {
            _logger.LogWarning("IMAP {Server} : structure des mails mal décrite, liste relue sans elle", Describe(account.Imap));
            ex.Data[RetryKey] = true;
            throw;
        }
    }

    /// <summary>Marque une erreur dont la cause vient d'être écartée : la même opération peut être refaite.</summary>
    private const string RetryKey = "QuaiMail.Retry";

    /// <summary>Longueur gardée d'un aperçu : une ligne de la liste, même large.</summary>
    private const int PreviewLength = 200;

    public Task<IReadOnlyList<MessageDetails>> GetDetailsAsync(Account account, string folder, IReadOnlyList<uint> uids, CancellationToken cancellationToken = default) =>
        uids.Count == 0 || _withoutStructure.ContainsKey(account.Id)
            ? Task.FromResult<IReadOnlyList<MessageDetails>>([])
            : WithImapAsync(account, async (client, ct) =>
            {
                var mailFolder = await OpenAsync(client, folder, FolderAccess.ReadOnly, ct).ConfigureAwait(false);
                try
                {
                    var request = new FetchRequest(MessageSummaryItems.UniqueId | MessageSummaryItems.BodyStructure | MessageSummaryItems.PreviewText);
                    var summaries = await mailFolder.FetchAsync(Ids(uids), request, ct).ConfigureAwait(false);
                    return (IReadOnlyList<MessageDetails>)[.. summaries.Select(s => new MessageDetails(s.UniqueId.Id, OneLine(s.PreviewText), BodyStructures.HasAttachments(s.Body)))];
                }
                catch (ImapProtocolException) when (_withoutStructure.TryAdd(account.Id, true))
                {
                    _logger.LogWarning("IMAP {Server} : structure des mails mal décrite, liste sans aperçu", Describe(account.Imap));
                    throw;
                }
                finally
                {
                    await CloseAsync(client, mailFolder).ConfigureAwait(false);
                }
            }, cancellationToken);

    /// <summary>Aperçu sur une ligne : espaces et retours réunis, caractères invisibles des lettres d'information retirés.</summary>
    private static string OneLine(string? text)
    {
        var words = new string([.. (text ?? string.Empty).Where(c => !char.IsControl(c) || char.IsWhiteSpace(c)).Where(c => c is not ('\u200B' or '\u200C' or '\u200D' or '\u2060' or '\uFEFF' or '\u00AD' or '\u034F'))])
            .Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries);
        return Agent.NewMailSummary.Clip(string.Join(' ', words), PreviewLength);
    }

    public Task<FolderStates> GetStatesAsync(Account account, string folder, IReadOnlyList<uint> uids, CancellationToken cancellationToken = default) =>
        WithImapAsync(account, async (client, ct) =>
        {
            var mailFolder = await OpenAsync(client, folder, FolderAccess.ReadOnly, ct).ConfigureAwait(false);
            try
            {
                var unread = await mailFolder.SearchAsync(MailKit.Search.SearchQuery.NotSeen.And(MailKit.Search.SearchQuery.NotDeleted), ct).ConfigureAwait(false);
                if (uids.Count == 0)
                {
                    return new FolderStates(mailFolder.UidValidity, []) { Unread = unread.Count };
                }

                var summaries = await mailFolder.FetchAsync(Ids(uids), new FetchRequest(MessageSummaryItems.UniqueId | MessageSummaryItems.Flags), ct).ConfigureAwait(false);
                return new FolderStates(mailFolder.UidValidity, [.. summaries.Where(s => s.Flags?.HasFlag(MessageFlags.Deleted) != true).Select(ToState)]) { Unread = unread.Count };
            }
            finally
            {
                await CloseAsync(client, mailFolder).ConfigureAwait(false);
            }
        }, cancellationToken);

    private static MessageState ToState(IMessageSummary summary)
    {
        var flags = summary.Flags ?? MessageFlags.None;
        return new MessageState(summary.UniqueId.Id, flags.HasFlag(MessageFlags.Seen), flags.HasFlag(MessageFlags.Flagged))
        {
            IsAnswered = flags.HasFlag(MessageFlags.Answered),
            IsForwarded = IsForwarded(summary),
        };
    }

    private const string ForwardedKeyword = "$Forwarded";

    private static bool IsForwarded(IMessageSummary summary) => summary.Keywords?.Contains(ForwardedKeyword, StringComparer.OrdinalIgnoreCase) == true;

    public Task MarkAnsweredAsync(Account account, string folder, uint uid, bool forwarded, CancellationToken cancellationToken = default) =>
        WithImapAsync(account, async (client, ct) =>
        {
            var mailFolder = await OpenAsync(client, folder, FolderAccess.ReadWrite, ct).ConfigureAwait(false);
            try
            {
                var request = forwarded ? new StoreFlagsRequest(StoreAction.Add, [ForwardedKeyword]) : new StoreFlagsRequest(StoreAction.Add, MessageFlags.Answered);
                await mailFolder.StoreAsync(Ids([uid]), request, ct).ConfigureAwait(false);
                return true;
            }
            finally
            {
                await CloseAsync(client, mailFolder).ConfigureAwait(false);
            }
        }, cancellationToken);

    public Task<MessageContent> GetMessageAsync(Account account, string folder, uint uid, CancellationToken cancellationToken = default) =>
        WithImapAsync(account, async (client, ct) =>
        {
            // Lecture seule : BODY.PEEK[], le mail n'est pas marqué lu par la lecture elle-même.
            var mailFolder = await OpenAsync(client, folder, FolderAccess.ReadOnly, ct).ConfigureAwait(false);
            try
            {
                var message = await mailFolder.GetMessageAsync(new UniqueId(uid), ct).ConfigureAwait(false);
                return MessageContent.FromMime(uid, message);
            }
            finally
            {
                await CloseAsync(client, mailFolder).ConfigureAwait(false);
            }
        }, cancellationToken);

    public Task SetFlagsAsync(Account account, string folder, uint uid, bool? seen, bool? flagged, CancellationToken cancellationToken = default) =>
        SetFlagsAsync(account, folder, [uid], seen, flagged, cancellationToken);

    public Task SetFlagsAsync(Account account, string folder, IReadOnlyList<uint> uids, bool? seen, bool? flagged, CancellationToken cancellationToken = default) =>
        WithImapAsync(account, async (client, ct) =>
        {
            var add = (seen == true ? MessageFlags.Seen : MessageFlags.None) | (flagged == true ? MessageFlags.Flagged : MessageFlags.None);
            var remove = (seen == false ? MessageFlags.Seen : MessageFlags.None) | (flagged == false ? MessageFlags.Flagged : MessageFlags.None);
            if (uids.Count == 0 || (add == MessageFlags.None && remove == MessageFlags.None))
            {
                return true;
            }

            var mailFolder = await OpenAsync(client, folder, FolderAccess.ReadWrite, ct).ConfigureAwait(false);
            try
            {
                var ids = Ids(uids);
                if (add != MessageFlags.None)
                {
                    await mailFolder.StoreAsync(ids, new StoreFlagsRequest(StoreAction.Add, add), ct).ConfigureAwait(false);
                }

                if (remove != MessageFlags.None)
                {
                    await mailFolder.StoreAsync(ids, new StoreFlagsRequest(StoreAction.Remove, remove), ct).ConfigureAwait(false);
                }

                return true;
            }
            finally
            {
                // Fermeture sans EXPUNGE : rien n'est jamais effacé au passage.
                await CloseAsync(client, mailFolder).ConfigureAwait(false);
            }
        }, cancellationToken);

    public async Task<SendOutcome> SendAsync(Account account, MimeKit.MimeMessage message, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(message);
        var password = await SecretAsync(account, account.Smtp, "SMTP", cancellationToken).ConfigureAwait(false);
        using (var smtp = new SmtpClient { Timeout = (int)Timeout.TotalMilliseconds, ServerCertificateValidationCallback = _certificateValidation, CheckCertificateRevocation = true })
        {
            await ConnectAsync(smtp, account, account.Smtp, "SMTP", password, cancellationToken).ConfigureAwait(false);
            try
            {
                await smtp.SendAsync(new SendRequest(message), cancellationToken).ConfigureAwait(false);
            }
            catch (Exception ex) when (Classify(ex) is { } error)
            {
                _logger.LogWarning("SMTP {Server} : envoi refusé ({Error}, {Type})", Describe(account.Smtp), error, ex.GetType().Name);
                throw new MailConnectionException(error, Describe(account.Smtp), "SMTP", ex)
                {
                    // Seule une réponse de refus prouve que rien n'est parti ; coupure ou silence : on ne sait pas.
                    MayHaveBeenSent = ex is not (SmtpCommandException or ServiceNotConnectedException or ServiceNotAuthenticatedException),
                };
            }
            finally
            {
                if (smtp.IsConnected)
                {
                    await smtp.DisconnectAsync(true, CancellationToken.None).ConfigureAwait(false);
                }
            }
        }

        _logger.LogInformation("Mail envoyé par {Server}", Describe(account.Smtp));
        if (ServerKeepsSentCopy(account))
        {
            return new SendOutcome(null, ServerKeepsCopy: true);
        }

        try
        {
            var folder = await WithImapAsync(account, async (client, ct) =>
            {
                if (await FindSpecialAsync(client, FolderRole.Sent, ct).ConfigureAwait(false) is not { } sent)
                {
                    return null;
                }

                await sent.AppendAsync(new AppendRequest(message, MessageFlags.Seen), ct).ConfigureAwait(false);
                return sent.FullName;
            }, cancellationToken).ConfigureAwait(false);
            return new SendOutcome(folder);
        }
        catch (MailConnectionException)
        {
            // Le mail est parti : seule sa copie manque. Déjà journalisé.
            return new SendOutcome(null);
        }
    }

    public Task<ServerCopy?> SaveDraftAsync(Account account, MimeKit.MimeMessage message, ServerCopy? previous, CancellationToken cancellationToken = default) =>
        WithImapAsync(account, async (client, ct) =>
        {
            if (await FindSpecialAsync(client, FolderRole.Drafts, ct).ConfigureAwait(false) is not { } drafts)
            {
                return null;
            }

            var appended = await drafts.AppendAsync(new AppendRequest(message, MessageFlags.Draft | MessageFlags.Seen), ct).ConfigureAwait(false);

            // Sans UIDPLUS, le serveur ne dit pas l'UID de la copie : retrouvée par son Message-Id, sinon elle ne pourrait
            // plus être remplacée et les brouillons s'empileraient.
            var uid = appended?.Id ?? await FindByMessageIdAsync(client, drafts, message.MessageId, ct).ConfigureAwait(false);
            if (previous is { Uid: { } old } && previous.Folder == drafts.FullName)
            {
                await RemoveAsync(client, account, drafts, [old], ct).ConfigureAwait(false);
            }

            return (ServerCopy?)new ServerCopy(drafts.FullName, uid);
        }, cancellationToken);

    /// <summary>UID du mail le plus récent qui porte ce Message-Id, <c>null</c> s'il n'y en a pas.</summary>
    private static async Task<uint?> FindByMessageIdAsync(ImapClient client, IMailFolder folder, string? messageId, CancellationToken cancellationToken)
    {
        if (string.IsNullOrEmpty(messageId))
        {
            return null;
        }

        await folder.OpenAsync(FolderAccess.ReadOnly, cancellationToken).ConfigureAwait(false);
        try
        {
            var found = await folder.SearchAsync(MailKit.Search.SearchQuery.HeaderContains("Message-Id", messageId), cancellationToken).ConfigureAwait(false);
            return found.Count == 0 ? null : found.Max(u => u.Id);
        }
        finally
        {
            await CloseAsync(client, folder).ConfigureAwait(false);
        }
    }

    public Task DeleteDraftAsync(Account account, ServerCopy copy, CancellationToken cancellationToken = default) =>
        WithImapAsync(account, async (client, ct) =>
        {
            if (copy.Uid is { } uid)
            {
                var folder = await client.GetFolderAsync(copy.Folder, ct).ConfigureAwait(false);
                await RemoveAsync(client, account, folder, [uid], ct).ConfigureAwait(false);
            }

            return true;
        }, cancellationToken);

    public Task<string> CreateFolderAsync(Account account, string? parent, string name, CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(name);
        return WithImapAsync(account, async (client, ct) =>
        {
            var root = parent is null ? Root(client) : await FolderAsync(client, parent, ct).ConfigureAwait(false);
            var created = await NamedAsync(account, () => root.CreateAsync(name, true, ct)).ConfigureAwait(false) ?? throw new FolderNotFoundException(name);
            await created.SubscribeAsync(ct).ConfigureAwait(false);
            return created.FullName;
        }, cancellationToken);
    }

    public Task<string> RenameFolderAsync(Account account, string folder, string name, CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(name);
        return WithImapAsync(account, async (client, ct) =>
        {
            var renamed = await FolderAsync(client, folder, ct).ConfigureAwait(false);
            await NamedAsync(account, async () =>
            {
                await renamed.RenameAsync(renamed.ParentFolder ?? Root(client), name, ct).ConfigureAwait(false);
                return true;
            }).ConfigureAwait(false);
            await renamed.SubscribeAsync(ct).ConfigureAwait(false);
            return renamed.FullName;
        }, cancellationToken);
    }

    public Task<bool> DeleteFolderAsync(Account account, string folder, CancellationToken cancellationToken = default) =>
        WithImapAsync(account, async (client, ct) =>
        {
            var doomed = await FolderAsync(client, folder, ct).ConfigureAwait(false);
            if (!doomed.Attributes.HasFlag(FolderAttributes.NoSelect))
            {
                // Supprimer un dossier emporte ses mails : vérifié au dernier moment, un mail a pu y arriver.
                await doomed.StatusAsync(StatusItems.Count, ct).ConfigureAwait(false);
                if (doomed.Count > 0)
                {
                    return false;
                }
            }

            await doomed.DeleteAsync(ct).ConfigureAwait(false);
            try
            {
                await doomed.UnsubscribeAsync(ct).ConfigureAwait(false);
            }
            catch (ImapCommandException)
            {
                // Abonnement déjà parti avec le dossier.
            }

            return true;
        }, cancellationToken);

    public Task<IReadOnlyList<uint>> GetUidsAsync(Account account, string folder, ReadFilter filter, CancellationToken cancellationToken = default) =>
        WithImapAsync(account, async (client, ct) =>
        {
            var mailFolder = await OpenAsync(client, folder, FolderAccess.ReadOnly, ct).ConfigureAwait(false);
            try
            {
                return (IReadOnlyList<uint>)[.. (await mailFolder.SearchAsync(FilterQuery(filter), ct).ConfigureAwait(false)).Select(u => u.Id)];
            }
            finally
            {
                await CloseAsync(client, mailFolder).ConfigureAwait(false);
            }
        }, cancellationToken);

    /// <summary>Racine des dossiers du compte.</summary>
    private static IMailFolder Root(ImapClient client) =>
        client.GetFolder(client.PersonalNamespaces.Count > 0 ? client.PersonalNamespaces[0] : new FolderNamespace('/', string.Empty));

    /// <summary>Nom de dossier refusé avant même d'être envoyé (il contient le séparateur du serveur) : erreur claire.</summary>
    private static async Task<T> NamedAsync<T>(Account account, Func<Task<T>> action)
    {
        try
        {
            return await action().ConfigureAwait(false);
        }
        catch (ArgumentException ex)
        {
            throw new MailConnectionException(MailError.InvalidFolderName, Describe(account.Imap), "IMAP", ex);
        }
    }

    public Task MoveAsync(Account account, string folder, uint uid, string target, CancellationToken cancellationToken = default) =>
        MoveAsync(account, folder, [uid], target, cancellationToken);

    public Task MoveAsync(Account account, string folder, IReadOnlyList<uint> uids, string target, CancellationToken cancellationToken = default) =>
        WithImapAsync(account, async (client, ct) =>
        {
            if (uids.Count > 0)
            {
                var destination = await FolderAsync(client, target, ct).ConfigureAwait(false);
                await MoveManyAsync(client, account, folder, uids, destination, ct).ConfigureAwait(false);
            }

            return true;
        }, cancellationToken);

    /// <summary>Message-Id cherchés par commande : une ligne trop longue serait refusée par certains serveurs.</summary>
    private const int IdsPerSearch = 20;

    public Task<int> MoveBackAsync(Account account, string folder, IReadOnlyList<string> messageIds, string target, CancellationToken cancellationToken = default) =>
        WithImapAsync(account, async (client, ct) =>
        {
            var wanted = messageIds.Where(id => id.Length > 0).ToHashSet(StringComparer.Ordinal);
            var newest = new Dictionary<string, uint>(StringComparer.Ordinal);
            var source = await OpenAsync(client, folder, FolderAccess.ReadOnly, ct).ConfigureAwait(false);
            try
            {
                foreach (var ids in wanted.Chunk(IdsPerSearch))
                {
                    var query = ids.Select(id => (MailKit.Search.SearchQuery)MailKit.Search.SearchQuery.HeaderContains("Message-Id", id)).Aggregate((a, b) => a.Or(b));
                    var found = await source.SearchAsync(query.And(MailKit.Search.SearchQuery.NotDeleted), ct).ConfigureAwait(false);
                    if (found.Count == 0)
                    {
                        continue;
                    }

                    foreach (var summary in await source.FetchAsync(found, new FetchRequest(MessageSummaryItems.UniqueId | MessageSummaryItems.Envelope), ct).ConfigureAwait(false))
                    {
                        var id = TrimId(summary.Envelope?.MessageId);
                        if (wanted.Contains(id) && summary.UniqueId.Id > newest.GetValueOrDefault(id))
                        {
                            newest[id] = summary.UniqueId.Id;
                        }
                    }
                }
            }
            finally
            {
                await CloseAsync(client, source).ConfigureAwait(false);
            }

            if (newest.Count > 0)
            {
                await MoveManyAsync(client, account, folder, [.. newest.Values], await FolderAsync(client, target, ct).ConfigureAwait(false), ct).ConfigureAwait(false);
            }

            return newest.Count;
        }, cancellationToken);

    public Task<bool> MoveToTrashAsync(Account account, string folder, uint uid, CancellationToken cancellationToken = default) =>
        MoveToTrashAsync(account, folder, [uid], cancellationToken);

    public Task<bool> MoveToTrashAsync(Account account, string folder, IReadOnlyList<uint> uids, CancellationToken cancellationToken = default) =>
        WithImapAsync(account, async (client, ct) =>
        {
            if (await FindSpecialAsync(client, FolderRole.Trash, ct).ConfigureAwait(false) is not { } trash
                || string.Equals(trash.FullName, folder, StringComparison.Ordinal))
            {
                return false;
            }

            if (uids.Count > 0)
            {
                await MoveManyAsync(client, account, folder, uids, trash, ct).ConfigureAwait(false);
            }

            return true;
        }, cancellationToken);

    public Task DeletePermanentlyAsync(Account account, string folder, uint uid, CancellationToken cancellationToken = default) =>
        DeletePermanentlyAsync(account, folder, [uid], cancellationToken);

    public Task DeletePermanentlyAsync(Account account, string folder, IReadOnlyList<uint> uids, CancellationToken cancellationToken = default) =>
        WithImapAsync(account, async (client, ct) =>
        {
            if (uids.Count > 0)
            {
                await RemoveAsync(client, account, await FolderAsync(client, folder, ct).ConfigureAwait(false), uids, ct).ConfigureAwait(false);
            }

            return true;
        }, cancellationToken);

    public Task<IReadOnlyList<MessageHeader>> SearchAsync(Account account, string folder, MailSearch search, int limit, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(search);
        return WithImapAsync(account, async (client, ct) =>
        {
            var mailFolder = await OpenAsync(client, folder, FolderAccess.ReadOnly, ct).ConfigureAwait(false);
            try
            {
                var uids = await mailFolder.SearchAsync(ToQuery(search), ct).ConfigureAwait(false);
                var found = new List<MessageHeader>();

                // Par paquets : la pièce jointe et l'heure exacte se vérifient sur les en-têtes, du plus récent au plus ancien.
                foreach (var chunk in uids.OrderByDescending(u => u.Id).Take(MaxExamined).Chunk(Math.Max(1, limit)))
                {
                    var summaries = await FetchHeadersAsync(account, request => mailFolder.FetchAsync(chunk, request, ct)).ConfigureAwait(false);
                    found.AddRange(summaries.Select(ToHeader).Where(search.Accepts).OrderByDescending(h => h.Uid));
                    if (found.Count >= limit)
                    {
                        break;
                    }
                }

                return (IReadOnlyList<MessageHeader>)[.. found.Take(limit)];
            }
            finally
            {
                await CloseAsync(client, mailFolder).ConfigureAwait(false);
            }
        }, cancellationToken);
    }

    /// <summary>Critères IMAP : chaque mot dans l'objet, l'expéditeur ou le texte ; jours élargis d'un de chaque côté (fuseaux horaires).</summary>
    private static MailKit.Search.SearchQuery ToQuery(MailSearch search)
    {
        MailKit.Search.SearchQuery query = MailKit.Search.SearchQuery.NotDeleted;
        foreach (var word in MailSearch.Words(search.Text))
        {
            query = query.And(MailKit.Search.SearchQuery.SubjectContains(word)
                .Or(MailKit.Search.SearchQuery.FromContains(word))
                .Or(MailKit.Search.SearchQuery.BodyContains(word)));
        }

        foreach (var word in MailSearch.Words(search.From))
        {
            query = query.And(MailKit.Search.SearchQuery.FromContains(word));
        }

        if (search.Start is { } start)
        {
            query = query.And(MailKit.Search.SearchQuery.SentSince(start.DateTime.AddDays(-1)));
        }

        if (search.End is { } end)
        {
            query = query.And(MailKit.Search.SearchQuery.SentBefore(end.DateTime.AddDays(1)));
        }

        return query;
    }

    public async Task DisconnectAsync(string accountId)
    {
        if (_sessions.TryRemove(accountId, out var session))
        {
            await session.DisposeAsync().ConfigureAwait(false);
        }
    }

    public async ValueTask DisposeAsync()
    {
        foreach (var id in _sessions.Keys.ToList())
        {
            await DisconnectAsync(id).ConfigureAwait(false);
        }
    }

    internal static string Describe(MailServer server) => $"{server.Host}:{server.Port}";

    private static async Task<IMailFolder> FolderAsync(ImapClient client, string folder, CancellationToken cancellationToken) =>
        string.Equals(folder, "INBOX", StringComparison.OrdinalIgnoreCase)
            ? client.Inbox
            : await client.GetFolderAsync(folder, cancellationToken).ConfigureAwait(false);

    private static async Task<IMailFolder> OpenAsync(ImapClient client, string folder, FolderAccess access, CancellationToken cancellationToken)
    {
        var mailFolder = await FolderAsync(client, folder, cancellationToken).ConfigureAwait(false);
        await mailFolder.OpenAsync(access, cancellationToken).ConfigureAwait(false);
        return mailFolder;
    }

    /// <summary>
    /// MOVE si le serveur le permet ; sinon copie, puis effacement de ces seuls mails (<see cref="PurgeAsync"/>, plutôt que
    /// le repli de MailKit, qui démarque les mails \\Deleted des autres logiciels le temps d'un EXPUNGE général). Une longue
    /// sélection part en une commande (MailKit la découpe si la ligne devient trop longue pour le serveur).
    /// </summary>
    private async Task MoveManyAsync(ImapClient client, Account account, string folder, IReadOnlyList<uint> uids, IMailFolder destination, CancellationToken cancellationToken)
    {
        var source = await OpenAsync(client, folder, FolderAccess.ReadWrite, cancellationToken).ConfigureAwait(false);
        try
        {
            if (client.Capabilities.Contains(ImapCapability.Move))
            {
                await source.MoveToAsync(Ids(uids), new MoveRequest(destination), cancellationToken).ConfigureAwait(false);
            }
            else
            {
                await source.CopyToAsync(Ids(uids), new CopyRequest(destination), cancellationToken).ConfigureAwait(false);
                await PurgeAsync(client, account, source, uids, cancellationToken).ConfigureAwait(false);
            }
        }
        finally
        {
            await CloseAsync(client, source).ConfigureAwait(false);
        }
    }

    /// <summary>Retire ces seuls mails (le brouillon remplacé, une sélection supprimée pour de bon).</summary>
    private async Task RemoveAsync(ImapClient client, Account account, IMailFolder folder, IReadOnlyList<uint> uids, CancellationToken cancellationToken)
    {
        await folder.OpenAsync(FolderAccess.ReadWrite, cancellationToken).ConfigureAwait(false);
        try
        {
            await PurgeAsync(client, account, folder, uids, cancellationToken).ConfigureAwait(false);
        }
        finally
        {
            await CloseAsync(client, folder).ConfigureAwait(false);
        }
    }

    /// <summary>
    /// Efface ces seuls mails du dossier ouvert : drapeau \\Deleted, puis UID EXPUNGE de ces seuls UID (UIDPLUS). Un
    /// serveur sans UIDPLUS n'a que l'EXPUNGE général, qui emporte tous les mails marqués \\Deleted : il n'est demandé que
    /// si les seuls marqués le sont par Quai Mail. Sinon les nôtres restent marqués (Quai Mail ne les montre plus) jusqu'à
    /// la prochaine occasion : aucun autre mail n'est jamais effacé.
    /// </summary>
    private async Task PurgeAsync(ImapClient client, Account account, IMailFolder folder, IReadOnlyList<uint> uids, CancellationToken cancellationToken)
    {
        var ids = Ids(uids);
        await folder.StoreAsync(ids, new StoreFlagsRequest(StoreAction.Add, MessageFlags.Deleted), cancellationToken).ConfigureAwait(false);
        if (client.Capabilities.Contains(ImapCapability.UidPlus))
        {
            await folder.ExpungeAsync(ids, new ExpungeRequest(), cancellationToken).ConfigureAwait(false);
            return;
        }

        var ours = _marked.GetOrAdd((account.Id, folder.FullName), _ => []);
        ours.UnionWith(uids);
        var marked = await folder.SearchAsync(MailKit.Search.SearchQuery.Deleted, cancellationToken).ConfigureAwait(false);
        if (marked.All(u => ours.Contains(u.Id)))
        {
            await folder.ExpungeAsync(cancellationToken).ConfigureAwait(false);
            ours.Clear();
        }
    }

    /// <summary>UID triés et sans doublon : le jeu envoyé au serveur est compact (« 3:9,12 »).</summary>
    private static UniqueIdSet Ids(IReadOnlyList<uint> uids) =>
        new(uids.Distinct().Select(uid => new UniqueId(uid)), MailKit.Search.SortOrder.Ascending);

    /// <summary>
    /// Dossier Brouillons, Envoyés, Corbeille… : le même que celui montré à l'utilisateur (<see cref="SpecialFolders"/>),
    /// annoncé par le serveur (SPECIAL-USE) ou reconnu à son nom.
    /// </summary>
    private static async Task<IMailFolder?> FindSpecialAsync(ImapClient client, FolderRole role, CancellationToken cancellationToken)
    {
        var folders = new List<IMailFolder>();
        var infos = new List<MailFolderInfo>();
        var namespaces = client.PersonalNamespaces.Count > 0 ? client.PersonalNamespaces : [new FolderNamespace('/', string.Empty)];
        foreach (var ns in namespaces)
        {
            foreach (var folder in await client.GetFoldersAsync(ns, StatusItems.None, subscribedOnly: false, cancellationToken).ConfigureAwait(false))
            {
                folders.Add(folder);
                infos.Add(ToInfo(folder, ns));
            }
        }

        var found = SpecialFolders.Complete(infos).FirstOrDefault(f => f.Role == role && f.CanSelect);
        return found is null ? null : folders.First(f => f.FullName == found.FullName);
    }

    /// <summary>Gmail et Outlook.com rangent eux-mêmes une copie de chaque mail envoyé : pas de doublon.</summary>
    internal static bool ServerKeepsSentCopy(Account account) =>
        account.Smtp.Host.EndsWith("gmail.com", StringComparison.OrdinalIgnoreCase)
        || account.Smtp.Host.EndsWith("googlemail.com", StringComparison.OrdinalIgnoreCase)
        || account.Smtp.Host.EndsWith("outlook.com", StringComparison.OrdinalIgnoreCase)
        || account.Smtp.Host.EndsWith("office365.com", StringComparison.OrdinalIgnoreCase);

    private static async Task CloseAsync(ImapClient client, IMailFolder folder)
    {
        if (folder.IsOpen && client.IsConnected)
        {
            await folder.CloseAsync(false, CancellationToken.None).ConfigureAwait(false);
        }
    }

    private static MailFolderInfo ToInfo(IMailFolder folder, FolderNamespace? ns)
    {
        var role = folder.Attributes switch
        {
            var a when a.HasFlag(FolderAttributes.Inbox) => FolderRole.Inbox,
            var a when a.HasFlag(FolderAttributes.Drafts) => FolderRole.Drafts,
            var a when a.HasFlag(FolderAttributes.Sent) => FolderRole.Sent,
            var a when a.HasFlag(FolderAttributes.Archive) => FolderRole.Archive,
            var a when a.HasFlag(FolderAttributes.Junk) => FolderRole.Junk,
            var a when a.HasFlag(FolderAttributes.Trash) => FolderRole.Trash,

            // Gmail n'a pas de dossier Archives : archiver, c'est quitter la boîte de réception pour « Tous les messages ».
            var a when a.HasFlag(FolderAttributes.All) && folder.FullName.StartsWith("[G", StringComparison.Ordinal) => FolderRole.Archive,
            _ => string.Equals(folder.FullName, "INBOX", StringComparison.OrdinalIgnoreCase) ? FolderRole.Inbox : FolderRole.None,
        };

        var relative = ns is { Path.Length: > 0 } && folder.FullName.StartsWith(ns.Path, StringComparison.Ordinal)
            ? folder.FullName[ns.Path.Length..]
            : folder.FullName;
        var depth = folder.DirectorySeparator == '\0' ? 0 : relative.Trim(folder.DirectorySeparator).Count(c => c == folder.DirectorySeparator);
        var canSelect = !folder.Attributes.HasFlag(FolderAttributes.NoSelect);
        return new MailFolderInfo(folder.FullName, folder.Name, depth, role, canSelect, canSelect ? folder.Unread : 0, canSelect ? folder.Count : 0);
    }

    internal static MessageHeader ToHeader(IMessageSummary summary)
    {
        var from = summary.Envelope?.From?.Mailboxes.FirstOrDefault();
        var date = summary.Envelope?.Date ?? summary.InternalDate ?? DateTimeOffset.MinValue;
        var flags = summary.Flags ?? MessageFlags.None;
        return new MessageHeader(
            summary.UniqueId.Id,
            summary.Envelope?.Subject ?? string.Empty,
            from?.Name ?? string.Empty,
            from?.Address ?? string.Empty,
            date,
            flags.HasFlag(MessageFlags.Seen),
            flags.HasFlag(MessageFlags.Flagged),
            (long)(summary.Size ?? 0))
        {
            HasAttachments = BodyStructures.HasAttachments(summary.Body),
            IsAnswered = flags.HasFlag(MessageFlags.Answered),
            IsForwarded = IsForwarded(summary),
            MessageId = TrimId(summary.Envelope?.MessageId),
            Thread = string.Join(' ', (summary.References ?? []).Append(summary.Envelope?.InReplyTo).Select(TrimId).Where(id => id.Length > 0).Distinct(StringComparer.Ordinal)),
        };
    }

    private static string TrimId(string? id) => (id ?? string.Empty).Trim('<', '>', ' ', '\t');

    private ImapClient CreateImap() => new()
    {
        Timeout = (int)Timeout.TotalMilliseconds,
        ServerCertificateValidationCallback = _certificateValidation,
        CheckCertificateRevocation = true,
    };

    private async Task<T> WithImapAsync<T>(Account account, Func<ImapClient, CancellationToken, Task<T>> action, CancellationToken cancellationToken)
    {
        var session = _sessions.GetOrAdd(account.Id, _ => new Session(CreateImap()));
        await session.Gate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            var reused = session.Client.IsConnected && session.Client.IsAuthenticated;
            if (!reused)
            {
                await ReconnectAsync(session.Client, account, cancellationToken).ConfigureAwait(false);
            }

            try
            {
                return await action(session.Client, cancellationToken).ConfigureAwait(false);
            }
            catch (Exception ex) when ((reused || ex.Data.Contains(RetryKey)) && !session.Client.IsConnected && Classify(ex) is MailError.ConnectionFailed or MailError.Protocol
                                       && !cancellationToken.IsCancellationRequested)
            {
                // Connexion gardée ouverte, coupée entre-temps (veille, réseau, serveur) : une reconnexion automatique, un essai de plus.
                _logger.LogInformation("IMAP {Server} : connexion coupée, reconnexion ({Type})", Describe(account.Imap), ex.GetType().Name);
                await ReconnectAsync(session.Client, account, cancellationToken).ConfigureAwait(false);
                try
                {
                    return await action(session.Client, cancellationToken).ConfigureAwait(false);
                }
                catch (Exception retry) when (Classify(retry) is { } error)
                {
                    _logger.LogWarning("IMAP {Server} : {Error} ({Type})", Describe(account.Imap), error, retry.GetType().Name);
                    throw new MailConnectionException(error, Describe(account.Imap), "IMAP", retry);
                }
            }
            catch (Exception ex) when (Classify(ex) is { } error)
            {
                // Connexion perdue en route : la prochaine opération se reconnecte.
                if (session.Client.IsConnected && error is MailError.Protocol or MailError.Timeout or MailError.ConnectionFailed)
                {
                    try
                    {
                        await session.Client.DisconnectAsync(false, CancellationToken.None).ConfigureAwait(false);
                    }
                    catch (Exception)
                    {
                        // Déjà coupée.
                    }
                }

                _logger.LogWarning("IMAP {Server} : {Error} ({Type})", Describe(account.Imap), error, ex.GetType().Name);
                throw new MailConnectionException(error, Describe(account.Imap), "IMAP", ex);
            }
        }
        finally
        {
            session.Gate.Release();
        }
    }

    /// <summary>
    /// Mot de passe du coffre, ou, pour un compte connecté par le navigateur, jeton d'accès (renouvelé si besoin).
    /// </summary>
    private async Task<string> SecretAsync(Account account, MailServer server, string protocol, CancellationToken cancellationToken)
    {
        if (account.Auth == AccountAuth.Password)
        {
            return _credentials.GetPassword(account.Id)
                ?? throw new MailConnectionException(MailError.MissingPassword, Describe(server), protocol);
        }

        if (_tokens is null)
        {
            throw new MailConnectionException(MailError.Authentication, Describe(server), protocol);
        }

        try
        {
            return await _tokens.GetAsync(account, cancellationToken).ConfigureAwait(false);
        }
        catch (OAuthException ex)
        {
            _logger.LogWarning("{Protocol} {Server} : autorisation {Error}", protocol, Describe(server), ex.Error);
            throw new MailConnectionException(ex.Error == OAuthError.Network ? MailError.ConnectionFailed : MailError.SignInExpired, Describe(server), protocol, ex);
        }
    }

    private async Task ReconnectAsync(ImapClient client, Account account, CancellationToken cancellationToken)
    {
        var password = await SecretAsync(account, account.Imap, "IMAP", cancellationToken).ConfigureAwait(false);
        if (client.IsConnected)
        {
            try
            {
                await client.DisconnectAsync(false, CancellationToken.None).ConfigureAwait(false);
            }
            catch (Exception)
            {
                // Déjà coupée.
            }
        }

        await ConnectAsync(client, account, account.Imap, "IMAP", password, cancellationToken).ConfigureAwait(false);
    }

    /// <summary>Connexion chiffrée, puis identification : mot de passe, ou XOAUTH2 avec le jeton d'accès.</summary>
    private async Task ConnectAsync(MailService client, Account account, MailServer server, string protocol, string secret, CancellationToken cancellationToken)
    {
        var options = server.Security == MailSecurity.StartTls ? SecureSocketOptions.StartTls : SecureSocketOptions.SslOnConnect;
        try
        {
            await client.ConnectAsync(server.Host, server.Port, options, cancellationToken).ConfigureAwait(false);
            if (account.Auth == AccountAuth.Password)
            {
                await client.AuthenticateAsync(account.UserName, secret, cancellationToken).ConfigureAwait(false);
            }
            else
            {
                await client.AuthenticateAsync(new SaslMechanismOAuth2(account.UserName, secret), cancellationToken).ConfigureAwait(false);
            }
        }
        catch (Exception ex) when (Classify(ex) is { } classified)
        {
            // Jeton refusé par le serveur (autorisation retirée) : oublié, et il faudra se reconnecter par le navigateur.
            var error = classified == MailError.Authentication && account.Auth != AccountAuth.Password ? MailError.SignInExpired : classified;
            if (error == MailError.SignInExpired)
            {
                _tokens?.Forget(account.Id);
            }

            _logger.LogWarning("{Protocol} {Server} : {Error} ({Type})", protocol, Describe(server), error, ex.GetType().Name);
            if (client.IsConnected)
            {
                try
                {
                    await client.DisconnectAsync(false, CancellationToken.None).ConfigureAwait(false);
                }
                catch (Exception)
                {
                    // Déjà coupée.
                }
            }

            throw new MailConnectionException(error, Describe(server), protocol, ex);
        }
    }

    /// <summary>Type d'erreur compréhensible ; <c>null</c> pour une annulation demandée (elle remonte telle quelle).</summary>
    internal static MailError? Classify(Exception ex) => ex switch
    {
        MailConnectionException mail => mail.Error,
        SocketException { SocketErrorCode: SocketError.HostNotFound or SocketError.NoData or SocketError.TryAgain } => MailError.HostNotFound,
        SocketException { SocketErrorCode: SocketError.TimedOut } => MailError.Timeout,
        SocketException => MailError.ConnectionFailed,
        SslHandshakeException { InnerException: System.Security.Authentication.AuthenticationException } => MailError.Certificate,
        SslHandshakeException => MailError.Tls,
        System.Security.Authentication.AuthenticationException => MailError.Certificate,
        MailKit.Security.AuthenticationException => MailError.Authentication,
        NotSupportedException when ex.Message.Contains("STARTTLS", StringComparison.OrdinalIgnoreCase) => MailError.Tls,
        TimeoutException => MailError.Timeout,
        IOException { InnerException: SocketException { SocketErrorCode: SocketError.TimedOut } } => MailError.Timeout,
        IOException => MailError.ConnectionFailed,
        ServiceNotConnectedException => MailError.ConnectionFailed,
        ImapProtocolException or SmtpProtocolException or ImapCommandException or SmtpCommandException or ProtocolException or CommandException => MailError.Protocol,
        FolderNotFoundException => MailError.Protocol,
        _ => null,
    };

    private sealed class Session(ImapClient client) : IAsyncDisposable
    {
        public ImapClient Client { get; } = client;

        public SemaphoreSlim Gate { get; } = new(1, 1);

        public async ValueTask DisposeAsync()
        {
            await Gate.WaitAsync().ConfigureAwait(false);
            try
            {
                if (Client.IsConnected)
                {
                    await Client.DisconnectAsync(true, CancellationToken.None).ConfigureAwait(false);
                }
            }
            catch (Exception)
            {
                // Fermeture au mieux.
            }
            finally
            {
                Client.Dispose();
                Gate.Release();
            }
        }
    }
}
