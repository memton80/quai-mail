using Microsoft.Data.Sqlite;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using QuaiMail.Core.Mail;

namespace QuaiMail.Core.Cache;

/// <summary>Résultat de recherche : un mail en cache, avec son compte et son dossier.</summary>
public sealed record SearchHit(string AccountId, string Folder, MessageHeader Header);

/// <summary>
/// Cache local des dossiers, des en-têtes et des mails déjà lus (SQLite, <c>%LOCALAPPDATA%\QuaiMail\cache\mail.db</c>) :
/// il permet d'afficher tout de suite ce qui était là la dernière fois, et de relire un mail sans connexion. Le serveur
/// reste la référence : le fichier peut être effacé à tout moment (<see cref="Clear"/>), il se reconstruit. Une base de
/// la version précédente est mise à niveau sans rien perdre ; illisible, elle est simplement recréée.
/// </summary>
public sealed class MailCache
{
    /// <summary>Version du schéma (<c>PRAGMA user_version</c>), atteinte depuis <see cref="BaseVersion"/> par <see cref="Upgrades"/>.</summary>
    internal const int SchemaVersion = 4;

    /// <summary>Plus ancien format repris (0.4.0 à 0.14.0) ; un format plus ancien, ou inconnu, fait recréer la base.</summary>
    private const int BaseVersion = 2;

    /// <summary>Un mail plus gros (grosses pièces jointes) n'est pas gardé : il est relu sur le serveur.</summary>
    internal long MaxContentSize { get; init; } = 10L * 1024 * 1024;

    /// <summary>Place maximale des mails gardés : au-delà, ceux lus il y a le plus longtemps sont oubliés.</summary>
    internal long MaxContentTotal { get; init; } = 200L * 1024 * 1024;

    private readonly string _path;
    private readonly ILogger _logger;
    private readonly Lock _gate = new();
    private bool _ready;

    public MailCache(string path, ILogger<MailCache>? logger = null)
    {
        _path = path;
        _logger = logger ?? NullLogger<MailCache>.Instance;
    }

    public string FilePath => _path;

    public void SaveFolders(string accountId, IReadOnlyList<MailFolderInfo> folders)
    {
        Run(connection =>
        {
            using var transaction = connection.BeginTransaction();
            Execute(connection, transaction, "DELETE FROM folders WHERE account = $account", ("$account", accountId));
            var order = 0;
            foreach (var folder in folders)
            {
                Execute(
                    connection,
                    transaction,
                    """
                    INSERT INTO folders (account, full_name, name, depth, role, can_select, unread, total, position)
                    VALUES ($account, $fullName, $name, $depth, $role, $canSelect, $unread, $total, $position)
                    """,
                    ("$account", accountId),
                    ("$fullName", folder.FullName),
                    ("$name", folder.Name),
                    ("$depth", folder.Depth),
                    ("$role", (int)folder.Role),
                    ("$canSelect", folder.CanSelect ? 1 : 0),
                    ("$unread", folder.Unread),
                    ("$total", folder.Total),
                    ("$position", order++));
            }

            // Messages des dossiers disparus du serveur.
            Execute(
                connection,
                transaction,
                "DELETE FROM messages WHERE account = $account AND folder NOT IN (SELECT full_name FROM folders WHERE account = $account)",
                ("$account", accountId));
            transaction.Commit();
        });
    }

    public IReadOnlyList<MailFolderInfo> GetFolders(string accountId) =>
        Query(connection =>
        {
            using var command = connection.CreateCommand();
            command.CommandText = "SELECT full_name, name, depth, role, can_select, unread, total FROM folders WHERE account = $account ORDER BY position";
            command.Parameters.AddWithValue("$account", accountId);
            using var reader = command.ExecuteReader();
            var folders = new List<MailFolderInfo>();
            while (reader.Read())
            {
                folders.Add(new MailFolderInfo(
                    reader.GetString(0),
                    reader.GetString(1),
                    reader.GetInt32(2),
                    Enum.IsDefined((FolderRole)reader.GetInt32(3)) ? (FolderRole)reader.GetInt32(3) : FolderRole.None,
                    reader.GetInt32(4) != 0,
                    reader.GetInt32(5),
                    reader.GetInt32(6)));
            }

            return (IReadOnlyList<MailFolderInfo>)folders;
        }) ?? [];

    /// <summary>
    /// Ajoute ou met à jour des en-têtes. Si l'UIDVALIDITY du dossier a changé, les en-têtes déjà en cache ne
    /// correspondent plus à rien : ils sont effacés d'abord.
    /// </summary>
    public void SaveMessages(string accountId, string folder, uint uidValidity, IReadOnlyList<MessageHeader> messages)
    {
        Run(connection =>
        {
            using var transaction = connection.BeginTransaction();
            Execute(
                connection,
                transaction,
                "DELETE FROM messages WHERE account = $account AND folder = $folder AND uid_validity <> $validity",
                ("$account", accountId),
                ("$folder", folder),
                ("$validity", (long)uidValidity));
            foreach (var message in messages)
            {
                Execute(
                    connection,
                    transaction,
                    """
                    INSERT INTO messages (account, folder, uid, uid_validity, subject, from_name, from_address, date, is_read, is_flagged, size, sender,
                        has_attachments, is_answered, is_forwarded, preview, message_id, thread)
                    VALUES ($account, $folder, $uid, $validity, $subject, $fromName, $fromAddress, $date, $isRead, $isFlagged, $size, $sender,
                        $hasAttachments, $isAnswered, $isForwarded, $preview, $messageId, $thread)
                    ON CONFLICT (account, folder, uid) DO UPDATE SET
                        uid_validity = excluded.uid_validity, subject = excluded.subject, from_name = excluded.from_name,
                        from_address = excluded.from_address, date = excluded.date, is_read = excluded.is_read,
                        is_flagged = excluded.is_flagged, size = excluded.size, sender = excluded.sender,
                        has_attachments = excluded.has_attachments, is_answered = excluded.is_answered, is_forwarded = excluded.is_forwarded,
                        preview = CASE WHEN excluded.preview = '' THEN preview ELSE excluded.preview END,
                        message_id = CASE WHEN excluded.message_id = '' THEN message_id ELSE excluded.message_id END,
                        thread = CASE WHEN excluded.thread = '' THEN thread ELSE excluded.thread END
                    """,
                    ("$account", accountId),
                    ("$folder", folder),
                    ("$uid", (long)message.Uid),
                    ("$validity", (long)uidValidity),
                    ("$subject", message.Subject),
                    ("$fromName", message.FromName),
                    ("$fromAddress", message.FromAddress),
                    ("$date", message.Date.ToUnixTimeMilliseconds()),
                    ("$isRead", message.IsRead ? 1 : 0),
                    ("$isFlagged", message.IsFlagged ? 1 : 0),
                    ("$size", message.Size),
                    ("$sender", $"{message.FromName} {message.FromAddress}".Trim()),
                    ("$hasAttachments", message.HasAttachments ? 1 : 0),
                    ("$isAnswered", message.IsAnswered ? 1 : 0),
                    ("$isForwarded", message.IsForwarded ? 1 : 0),
                    ("$preview", message.Preview),
                    ("$messageId", message.MessageId),
                    ("$thread", message.Thread));
            }

            transaction.Commit();
        });
    }

    /// <summary>
    /// Une page lue sur le serveur : ses en-têtes sont ajoutés ou mis à jour, et ceux que le cache a en plus dans la même
    /// tranche du dossier sont effacés : supprimés ou déplacés depuis un autre appareil, ils ne doivent plus être trouvés.
    /// </summary>
    /// <param name="skip">Nombre de mails plus récents que cette page (0 : la page commence par le plus récent).</param>
    /// <param name="olderThan">Plus petit UID déjà lu avant cette page : ce qui est entre les deux pages a disparu aussi.</param>
    /// <param name="filter">Une page filtrée (non lus…) ne dit rien des autres mails : rien n'est effacé.</param>
    public void SavePage(string accountId, string folder, MessagePage page, int skip = 0, uint? olderThan = null, ReadFilter filter = ReadFilter.All)
    {
        SaveMessages(accountId, folder, page.UidValidity, page.Messages);
        if (filter != ReadFilter.All || (page.Messages.Count == 0 && page.Total > 0))
        {
            return;
        }

        // Les numéros d'un dossier suivent l'ordre des UID : la page est une tranche continue.
        var low = skip + page.Messages.Count >= page.Total ? 0u : page.Messages.Min(m => m.Uid);
        var high = skip == 0 ? (page.UidNext > 0 ? page.UidNext - 1 : uint.MaxValue)
            : olderThan is > 0 ? olderThan.Value - 1
            : page.Messages.Select(m => m.Uid).DefaultIfEmpty().Max();
        Run(connection =>
        {
            using var transaction = connection.BeginTransaction();
            Execute(
                connection,
                transaction,
                $"""
                DELETE FROM messages WHERE account = $account AND folder = $folder AND uid BETWEEN $low AND $high
                AND uid NOT IN ({string.Join(',', page.Messages.Select(m => m.Uid))})
                """,
                ("$account", accountId),
                ("$folder", folder),
                ("$low", (long)low),
                ("$high", (long)high));
            transaction.Commit();
        });
    }

    /// <summary>Met des mails du cache dans l'état donné par le serveur (lu, étoile) et efface ceux qu'il n'a plus.</summary>
    /// <param name="asked">UID demandés au serveur.</param>
    /// <returns>Ceux que le serveur n'a plus. Dossier renuméroté (autre UIDVALIDITY) : tous, aucun UID connu ne vaut plus.</returns>
    public IReadOnlyList<uint> ApplyStates(string accountId, string folder, IReadOnlyCollection<uint> asked, FolderStates states)
    {
        if (states.UidValidity == 0 || asked.Count == 0)
        {
            return [];
        }

        var renumbered = GetUidValidity(accountId, folder) is { } known && known != states.UidValidity;
        var present = renumbered ? [] : states.States.ToDictionary(s => s.Uid);
        var gone = asked.Where(uid => !present.ContainsKey(uid)).ToList();
        Run(connection =>
        {
            using var transaction = connection.BeginTransaction();
            Execute(
                connection,
                transaction,
                $"DELETE FROM messages WHERE account = $account AND folder = $folder AND uid IN ({string.Join(',', gone)})",
                ("$account", accountId),
                ("$folder", folder));
            foreach (var state in present.Values)
            {
                Execute(
                    connection,
                    transaction,
                    """
                    UPDATE messages SET is_read = $isRead, is_flagged = $isFlagged, is_answered = $isAnswered, is_forwarded = $isForwarded
                    WHERE account = $account AND folder = $folder AND uid = $uid
                    AND (is_read <> $isRead OR is_flagged <> $isFlagged OR is_answered <> $isAnswered OR is_forwarded <> $isForwarded)
                    """,
                    ("$isRead", state.IsRead ? 1 : 0),
                    ("$isFlagged", state.IsFlagged ? 1 : 0),
                    ("$isAnswered", state.IsAnswered ? 1 : 0),
                    ("$isForwarded", state.IsForwarded ? 1 : 0),
                    ("$account", accountId),
                    ("$folder", folder),
                    ("$uid", (long)state.Uid));
            }

            transaction.Commit();
        });
        return gone;
    }

    /// <summary>Mail auquel l'utilisateur vient de répondre, ou qu'il vient de transférer.</summary>
    public void MarkAnswered(AnsweredMail mail)
    {
        ArgumentNullException.ThrowIfNull(mail);
        Run(connection =>
        {
            using var transaction = connection.BeginTransaction();
            Execute(
                connection,
                transaction,
                $"UPDATE messages SET {(mail.Forwarded ? "is_forwarded" : "is_answered")} = 1 WHERE account = $account AND folder = $folder AND uid = $uid",
                ("$account", mail.AccountId),
                ("$folder", mail.Folder),
                ("$uid", (long)mail.Uid));
            transaction.Commit();
        });
    }

    /// <summary>Mails d'un dossier marqués lus d'un coup (affichés ou non).</summary>
    public void MarkRead(string accountId, string folder, IReadOnlyCollection<uint> uids) =>
        Run(connection =>
        {
            using var transaction = connection.BeginTransaction();
            Execute(
                connection,
                transaction,
                $"UPDATE messages SET is_read = 1 WHERE account = $account AND folder = $folder AND is_read = 0 AND uid IN ({string.Join(',', uids)})",
                ("$account", accountId),
                ("$folder", folder));
            transaction.Commit();
        });

    /// <summary>Aperçu et pièces jointes de mails déjà en cache (lus après leur en-tête).</summary>
    public void SaveDetails(string accountId, string folder, IReadOnlyList<MessageDetails> details) =>
        Run(connection =>
        {
            using var transaction = connection.BeginTransaction();
            foreach (var item in details)
            {
                Execute(
                    connection,
                    transaction,
                    """
                    UPDATE messages SET has_attachments = $hasAttachments, preview = CASE WHEN $preview = '' THEN preview ELSE $preview END
                    WHERE account = $account AND folder = $folder AND uid = $uid
                    """,
                    ("$hasAttachments", item.HasAttachments ? 1 : 0),
                    ("$preview", item.Preview),
                    ("$account", accountId),
                    ("$folder", folder),
                    ("$uid", (long)item.Uid));
            }

            transaction.Commit();
        });

    /// <summary>UID en cache de chaque dossier d'un compte, les <paramref name="limit"/> plus récents (à comparer au serveur).</summary>
    public IReadOnlyDictionary<string, List<uint>> GetCachedUids(string accountId, int limit) =>
        Query(connection =>
        {
            using var command = connection.CreateCommand();
            command.CommandText = """
                SELECT folder, uid FROM (
                    SELECT folder, uid, ROW_NUMBER() OVER (PARTITION BY folder ORDER BY uid DESC) AS rank FROM messages WHERE account = $account)
                WHERE rank <= $limit ORDER BY folder, uid DESC
                """;
            command.Parameters.AddWithValue("$account", accountId);
            command.Parameters.AddWithValue("$limit", limit);
            using var reader = command.ExecuteReader();
            var folders = new Dictionary<string, List<uint>>(StringComparer.Ordinal);
            while (reader.Read())
            {
                var folder = reader.GetString(0);
                if (!folders.TryGetValue(folder, out var uids))
                {
                    folders[folder] = uids = [];
                }

                uids.Add((uint)reader.GetInt64(1));
            }

            return folders;
        }) ?? [];

    /// <summary>UIDVALIDITY des mails en cache d'un dossier, ou <c>null</c> s'il n'y en a aucun.</summary>
    public uint? GetUidValidity(string accountId, string folder) =>
        (uint?)(Query(connection =>
        {
            using var command = connection.CreateCommand();
            command.CommandText = "SELECT uid_validity FROM messages WHERE account = $account AND folder = $folder LIMIT 1";
            command.Parameters.AddWithValue("$account", accountId);
            command.Parameters.AddWithValue("$folder", folder);
            return command.ExecuteScalar();
        }) as long?);

    /// <summary>Texte d'un mail lu, gardé pour la recherche plein texte (tronqué à 100 000 caractères).</summary>
    public void IndexBody(string accountId, string folder, uint uid, string text) =>
        Run(connection =>
        {
            using var transaction = connection.BeginTransaction();
            Execute(
                connection,
                transaction,
                "UPDATE messages SET body = $body WHERE account = $account AND folder = $folder AND uid = $uid",
                ("$body", text.Length > 100_000 ? text[..100_000] : text),
                ("$account", accountId),
                ("$folder", folder),
                ("$uid", (long)uid));
            transaction.Commit();
        });

    /// <summary>
    /// Garde un mail complet (MIME, pièces jointes comprises) pour le relire sans connexion. Seulement s'il est dans le
    /// cache : son contenu part avec son en-tête (supprimé, déplacé, dossier renuméroté).
    /// </summary>
    public void SaveContent(string accountId, string folder, uint uid, byte[] mime)
    {
        ArgumentNullException.ThrowIfNull(mime);
        if (mime.Length == 0 || mime.Length > MaxContentSize)
        {
            return;
        }

        Run(connection =>
        {
            using var transaction = connection.BeginTransaction();
            Execute(
                connection,
                transaction,
                """
                INSERT INTO contents (account, folder, uid, size, used, mime)
                SELECT $account, $folder, $uid, $size, (SELECT COALESCE(MAX(used), 0) + 1 FROM contents), $mime
                WHERE EXISTS (SELECT 1 FROM messages WHERE account = $account AND folder = $folder AND uid = $uid)
                ON CONFLICT (account, folder, uid) DO UPDATE SET size = excluded.size, used = excluded.used, mime = excluded.mime
                """,
                ("$account", accountId),
                ("$folder", folder),
                ("$uid", (long)uid),
                ("$size", (long)mime.Length),
                ("$mime", mime));
            Execute(
                connection,
                transaction,
                """
                DELETE FROM contents WHERE rowid IN (
                    SELECT id FROM (SELECT rowid AS id, SUM(size) OVER (ORDER BY used DESC) AS total FROM contents) WHERE total > $max)
                """,
                ("$max", MaxContentTotal));
            transaction.Commit();
        });
    }

    /// <summary>Mail complet gardé par <see cref="SaveContent"/>, <c>null</c> s'il ne l'est pas (ou plus).</summary>
    public byte[]? GetContent(string accountId, string folder, uint uid) =>
        Query(connection =>
        {
            byte[]? mime;
            using (var command = connection.CreateCommand())
            {
                command.CommandText = "SELECT mime FROM contents WHERE account = $account AND folder = $folder AND uid = $uid";
                command.Parameters.AddWithValue("$account", accountId);
                command.Parameters.AddWithValue("$folder", folder);
                command.Parameters.AddWithValue("$uid", (long)uid);
                mime = command.ExecuteScalar() as byte[];
            }

            if (mime is not null)
            {
                using var transaction = connection.BeginTransaction();
                Execute(
                    connection,
                    transaction,
                    "UPDATE contents SET used = (SELECT MAX(used) + 1 FROM contents) WHERE account = $account AND folder = $folder AND uid = $uid",
                    ("$account", accountId),
                    ("$folder", folder),
                    ("$uid", (long)uid));
                transaction.Commit();
            }

            return mime;
        });

    /// <summary>Retire un mail (déplacé, supprimé).</summary>
    public void RemoveMessage(string accountId, string folder, uint uid) => RemoveMessages(accountId, folder, [uid]);

    /// <summary>Retire plusieurs mails d'un dossier (sélection supprimée ou déplacée), en une transaction.</summary>
    public void RemoveMessages(string accountId, string folder, IReadOnlyCollection<uint> uids) =>
        Run(connection =>
        {
            using var transaction = connection.BeginTransaction();
            foreach (var uid in uids)
            {
                Execute(
                    connection,
                    transaction,
                    "DELETE FROM messages WHERE account = $account AND folder = $folder AND uid = $uid",
                    ("$account", accountId),
                    ("$folder", folder),
                    ("$uid", (long)uid));
            }

            transaction.Commit();
        });

    /// <summary>
    /// Recherche plein texte (SQLite FTS5) dans les en-têtes en cache et le texte des mails déjà lus, sans tenir compte
    /// des accents ni de la casse ; chaque mot doit apparaître (début de mot). Les plus récents d'abord.
    /// </summary>
    public IReadOnlyList<SearchHit> Search(string text, int limit) => Search(new MailSearch { Text = text }, limit);

    /// <summary>Même recherche avec ses filtres : expéditeur, dates, pièce jointe (sans mot, les filtres seuls suffisent).</summary>
    public IReadOnlyList<SearchHit> Search(MailSearch search, int limit)
    {
        ArgumentNullException.ThrowIfNull(search);
        var query = FtsQuery(search);
        if (query.Length == 0 && !search.HasFilters)
        {
            return [];
        }

        return Query(connection =>
        {
            using var command = connection.CreateCommand();
            var conditions = new List<string>();
            if (query.Length > 0)
            {
                conditions.Add("search MATCH $query");
                command.Parameters.AddWithValue("$query", query);
            }

            if (search.Start is { } start)
            {
                conditions.Add("m.date >= $start");
                command.Parameters.AddWithValue("$start", start.ToUnixTimeMilliseconds());
            }

            if (search.End is { } end)
            {
                conditions.Add("m.date < $end");
                command.Parameters.AddWithValue("$end", end.ToUnixTimeMilliseconds());
            }

            if (search.WithAttachment)
            {
                conditions.Add("m.has_attachments = 1");
            }

            command.CommandText = $"""
                SELECT m.account, m.folder, {HeaderColumns("m.")}
                FROM {(query.Length > 0 ? "search JOIN messages m ON m.rowid = search.rowid" : "messages m")}
                {(conditions.Count > 0 ? "WHERE " + string.Join(" AND ", conditions) : string.Empty)} ORDER BY m.date DESC LIMIT $limit
                """;
            command.Parameters.AddWithValue("$limit", limit);
            using var reader = command.ExecuteReader();
            var hits = new List<SearchHit>();
            while (reader.Read())
            {
                hits.Add(new SearchHit(reader.GetString(0), reader.GetString(1), ReadHeader(reader, 2)));
            }

            return (IReadOnlyList<SearchHit>)hits;
        }) ?? [];
    }

    /// <summary>
    /// Expéditeurs déjà reçus dont le nom ou l'adresse contient ces débuts de mots, les plus fréquents d'abord (complétion des
    /// destinataires). Indésirables et corbeille exclus.
    /// </summary>
    public IReadOnlyList<(string Name, string Address)> FindSenders(string text, int limit)
    {
        var query = FtsQuery(new MailSearch { From = text });
        if (query.Length == 0)
        {
            return [];
        }

        return Query(connection =>
        {
            using var command = connection.CreateCommand();
            command.CommandText = """
                SELECT MAX(m.from_name), lower(m.from_address) AS address FROM search
                JOIN messages m ON m.rowid = search.rowid
                LEFT JOIN folders f ON f.account = m.account AND f.full_name = m.folder
                WHERE search MATCH $query AND m.from_address <> '' AND COALESCE(f.role, 0) NOT IN ($junk, $trash)
                GROUP BY address ORDER BY COUNT(*) DESC, MAX(m.date) DESC LIMIT $limit
                """;
            command.Parameters.AddWithValue("$query", query);
            command.Parameters.AddWithValue("$junk", (int)FolderRole.Junk);
            command.Parameters.AddWithValue("$trash", (int)FolderRole.Trash);
            command.Parameters.AddWithValue("$limit", limit);
            using var reader = command.ExecuteReader();
            var senders = new List<(string, string)>();
            while (reader.Read())
            {
                senders.Add((reader.GetString(0), reader.GetString(1)));
            }

            return (IReadOnlyList<(string, string)>)senders;
        }) ?? [];
    }

    /// <summary>
    /// Requête FTS5 sûre : chaque mot entre guillemets (aucune syntaxe de l'utilisateur interprétée), en début de mot ; ceux
    /// de l'expéditeur dans sa colonne seulement.
    /// </summary>
    internal static string FtsQuery(MailSearch search) =>
        string.Join(" AND ", new[] { string.Join(' ', MailSearch.Words(search.Text).Select(Term)) }
            .Concat(MailSearch.Words(search.From).Select(w => "sender : " + Term(w)))
            .Where(part => part.Length > 0));

    private static string Term(string word) => "\"" + word.Replace("\"", "\"\"", StringComparison.Ordinal) + "\"*";

    private static string HeaderColumns(string prefix = "") => string.Join(", ", new[]
    {
        "uid", "subject", "from_name", "from_address", "date", "is_read", "is_flagged", "size",
        "has_attachments", "is_answered", "is_forwarded", "preview", "message_id", "thread",
    }.Select(column => prefix + column));

    /// <summary>En-tête lu dans l'ordre de <see cref="HeaderColumns"/>, à partir de la colonne <paramref name="at"/>.</summary>
    private static MessageHeader ReadHeader(SqliteDataReader reader, int at) =>
        new(
            (uint)reader.GetInt64(at),
            reader.GetString(at + 1),
            reader.GetString(at + 2),
            reader.GetString(at + 3),
            DateTimeOffset.FromUnixTimeMilliseconds(reader.GetInt64(at + 4)),
            reader.GetInt32(at + 5) != 0,
            reader.GetInt32(at + 6) != 0,
            reader.GetInt64(at + 7))
        {
            HasAttachments = reader.GetInt32(at + 8) != 0,
            IsAnswered = reader.GetInt32(at + 9) != 0,
            IsForwarded = reader.GetInt32(at + 10) != 0,
            Preview = reader.GetString(at + 11),
            MessageId = reader.GetString(at + 12),
            Thread = reader.GetString(at + 13),
        };

    /// <summary>En-têtes en cache, du plus récent (plus grand UID) au plus ancien ; seulement les lus (ou non lus) avec un filtre.</summary>
    public IReadOnlyList<MessageHeader> GetMessages(string accountId, string folder, int skip, int take, ReadFilter filter = ReadFilter.All) =>
        Query(connection =>
        {
            using var command = connection.CreateCommand();
            command.CommandText = $"""
                SELECT {HeaderColumns()} FROM messages
                WHERE account = $account AND folder = $folder{filter switch
                {
                    ReadFilter.Unread => " AND is_read = 0",
                    ReadFilter.Read => " AND is_read = 1",
                    ReadFilter.Flagged => " AND is_flagged = 1",
                    _ => string.Empty,
                }}
                ORDER BY uid DESC LIMIT $take OFFSET $skip
                """;
            command.Parameters.AddWithValue("$account", accountId);
            command.Parameters.AddWithValue("$folder", folder);
            command.Parameters.AddWithValue("$take", take);
            command.Parameters.AddWithValue("$skip", skip);
            using var reader = command.ExecuteReader();
            var messages = new List<MessageHeader>();
            while (reader.Read())
            {
                messages.Add(ReadHeader(reader, 0));
            }

            return (IReadOnlyList<MessageHeader>)messages;
        }) ?? [];

    /// <summary>Tout ce qui concerne un compte (compte supprimé).</summary>
    public void RemoveAccount(string accountId) =>
        Run(connection =>
        {
            using var transaction = connection.BeginTransaction();
            Execute(connection, transaction, "DELETE FROM messages WHERE account = $account", ("$account", accountId));
            Execute(connection, transaction, "DELETE FROM folders WHERE account = $account", ("$account", accountId));
            transaction.Commit();
        });

    /// <summary>Efface le fichier du cache : tout sera relu depuis les serveurs.</summary>
    public void Clear()
    {
        lock (_gate)
        {
            SqliteConnection.ClearAllPools();
            foreach (var file in new[] { _path, _path + "-wal", _path + "-shm", _path + "-journal" })
            {
                if (File.Exists(file))
                {
                    File.Delete(file);
                }
            }

            _ready = false;
        }

        _logger.LogInformation("Cache local effacé");
    }

    private SqliteConnection Open()
    {
        lock (_gate)
        {
            if (!_ready)
            {
                Prepare();
                _ready = true;
            }
        }

        var connection = new SqliteConnection(ConnectionString);
        connection.Open();
        return connection;
    }

    private string ConnectionString => new SqliteConnectionStringBuilder { DataSource = _path, Mode = SqliteOpenMode.ReadWriteCreate, Pooling = true }.ToString();

    /// <summary>Crée la base, la met à niveau, ou la recrée si elle est d'un format inconnu ou illisible.</summary>
    private void Prepare()
    {
        Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(_path))!);
        try
        {
            if (TryPrepare())
            {
                return;
            }
        }
        catch (SqliteException ex)
        {
            _logger.LogWarning("Cache local illisible ({Code}), recréé", ex.SqliteErrorCode);
        }

        SqliteConnection.ClearAllPools();
        foreach (var file in new[] { _path, _path + "-wal", _path + "-shm", _path + "-journal" })
        {
            if (File.Exists(file))
            {
                File.Delete(file);
            }
        }

        if (!TryPrepare())
        {
            throw new InvalidOperationException("Cache local impossible à créer.");
        }
    }

    private bool TryPrepare()
    {
        using var connection = new SqliteConnection(ConnectionString);
        connection.Open();
        using (var pragma = connection.CreateCommand())
        {
            pragma.CommandText = "PRAGMA journal_mode = WAL;";
            pragma.ExecuteNonQuery();
        }

        var version = QueryVersion(connection);
        if (version is not 0 and (< BaseVersion or > SchemaVersion))
        {
            _logger.LogInformation("Cache local d'une autre version ({Version}), recréé", version);
            return false;
        }

        if (version == 0)
        {
            Script(connection, BaseSchema, BaseVersion);
            version = BaseVersion;
        }
        else if (version < SchemaVersion)
        {
            _logger.LogInformation("Cache local de la version {Version} mis à niveau, sans rien perdre", version);
        }

        while (version < SchemaVersion)
        {
            version++;
            Script(connection, Upgrades[version], version);
        }

        return true;
    }

    /// <summary>Un script de schéma et son numéro de version, d'un bloc : une coupure au milieu ne laisse rien à moitié fait.</summary>
    private static void Script(SqliteConnection connection, string sql, long version)
    {
        using var transaction = connection.BeginTransaction();
        Execute(connection, transaction, sql);
        Execute(connection, transaction, $"PRAGMA user_version = {version}");
        transaction.Commit();
    }

    /// <summary>Ce qui mène d'une version à la suivante (clé : version atteinte). Les données déjà là restent.</summary>
    private static readonly Dictionary<long, string> Upgrades = new()
    {
        // Mails déjà lus gardés entiers ; l'index de recherche ne bouge plus quand seuls les drapeaux changent.
        [3] = """
            CREATE TABLE contents (
                account TEXT NOT NULL, folder TEXT NOT NULL, uid INTEGER NOT NULL, size INTEGER NOT NULL,
                used INTEGER NOT NULL, mime BLOB NOT NULL, PRIMARY KEY (account, folder, uid));
            CREATE TRIGGER messages_ad_content AFTER DELETE ON messages BEGIN
                DELETE FROM contents WHERE account = old.account AND folder = old.folder AND uid = old.uid;
            END;
            DROP TRIGGER messages_au;
            CREATE TRIGGER messages_au AFTER UPDATE OF subject, sender, body ON messages BEGIN
                INSERT INTO search (search, rowid, subject, sender, body) VALUES ('delete', old.rowid, old.subject, old.sender, old.body);
                INSERT INTO search (rowid, subject, sender, body) VALUES (new.rowid, new.subject, new.sender, new.body);
            END;
            """,

        // Trombone, aperçu, répondu / transféré, conversation : remplis à la prochaine lecture de chaque dossier.
        [4] = """
            ALTER TABLE messages ADD COLUMN has_attachments INTEGER NOT NULL DEFAULT 0;
            ALTER TABLE messages ADD COLUMN is_answered INTEGER NOT NULL DEFAULT 0;
            ALTER TABLE messages ADD COLUMN is_forwarded INTEGER NOT NULL DEFAULT 0;
            ALTER TABLE messages ADD COLUMN preview TEXT NOT NULL DEFAULT '';
            ALTER TABLE messages ADD COLUMN message_id TEXT NOT NULL DEFAULT '';
            ALTER TABLE messages ADD COLUMN thread TEXT NOT NULL DEFAULT '';
            """,
    };

    private const string BaseSchema = """
            CREATE TABLE folders (
                account TEXT NOT NULL, full_name TEXT NOT NULL, name TEXT NOT NULL, depth INTEGER NOT NULL,
                role INTEGER NOT NULL, can_select INTEGER NOT NULL, unread INTEGER NOT NULL, total INTEGER NOT NULL,
                position INTEGER NOT NULL, PRIMARY KEY (account, full_name));
            CREATE TABLE messages (
                account TEXT NOT NULL, folder TEXT NOT NULL, uid INTEGER NOT NULL, uid_validity INTEGER NOT NULL,
                subject TEXT NOT NULL, from_name TEXT NOT NULL, from_address TEXT NOT NULL, date INTEGER NOT NULL,
                is_read INTEGER NOT NULL, is_flagged INTEGER NOT NULL, size INTEGER NOT NULL,
                sender TEXT NOT NULL DEFAULT '', body TEXT NOT NULL DEFAULT '',
                PRIMARY KEY (account, folder, uid));
            CREATE VIRTUAL TABLE search USING fts5(
                subject, sender, body, content = 'messages', content_rowid = 'rowid', tokenize = 'unicode61 remove_diacritics 2');
            CREATE TRIGGER messages_ai AFTER INSERT ON messages BEGIN
                INSERT INTO search (rowid, subject, sender, body) VALUES (new.rowid, new.subject, new.sender, new.body);
            END;
            CREATE TRIGGER messages_ad AFTER DELETE ON messages BEGIN
                INSERT INTO search (search, rowid, subject, sender, body) VALUES ('delete', old.rowid, old.subject, old.sender, old.body);
            END;
            CREATE TRIGGER messages_au AFTER UPDATE ON messages BEGIN
                INSERT INTO search (search, rowid, subject, sender, body) VALUES ('delete', old.rowid, old.subject, old.sender, old.body);
                INSERT INTO search (rowid, subject, sender, body) VALUES (new.rowid, new.subject, new.sender, new.body);
            END;
            """;

    private static long QueryVersion(SqliteConnection connection)
    {
        using var command = connection.CreateCommand();
        command.CommandText = "PRAGMA user_version;";
        return (long)(command.ExecuteScalar() ?? 0L);
    }

    private void Run(Action<SqliteConnection> action) => Query(connection =>
    {
        action(connection);
        return string.Empty;
    });

    /// <summary>Une erreur de cache n'empêche jamais de lire ses mails : elle est journalisée, et l'appelant passe au serveur.</summary>
    private T? Query<T>(Func<SqliteConnection, T?> query)
        where T : class
    {
        try
        {
            using var connection = Open();
            return query(connection);
        }
        catch (Exception ex) when (ex is SqliteException or IOException or UnauthorizedAccessException or InvalidOperationException)
        {
            _logger.LogWarning("Cache local indisponible ({Error})", ex.GetType().Name);
            return null;
        }
    }

    private static void Execute(SqliteConnection connection, SqliteTransaction transaction, string sql, params (string Name, object Value)[] parameters)
    {
        using var command = connection.CreateCommand();
        command.Transaction = transaction;
        command.CommandText = sql;
        foreach (var (name, value) in parameters)
        {
            command.Parameters.AddWithValue(name, value);
        }

        command.ExecuteNonQuery();
    }
}
