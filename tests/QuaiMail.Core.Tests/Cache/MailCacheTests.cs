using Microsoft.Data.Sqlite;
using QuaiMail.Core.Cache;
using QuaiMail.Core.Mail;
using QuaiMail.Core.Tests.Support;

namespace QuaiMail.Core.Tests.Cache;

public sealed class MailCacheTests : IDisposable
{
    private readonly TempDirectory _temp = new();
    private readonly MailCache _cache;

    public MailCacheTests()
    {
        _cache = new MailCache(Path.Combine(_temp.Path, "cache", "mail.db"));
    }

    public void Dispose()
    {
        SqliteConnection.ClearAllPools();
        _temp.Dispose();
    }

    [Fact]
    public void Folders_are_kept_per_account_in_their_order()
    {
        var folders = new[]
        {
            new MailFolderInfo("INBOX", "INBOX", 0, FolderRole.Inbox, true, 3, 10),
            new MailFolderInfo("Archives", "Archives", 0, FolderRole.None, false, 0, 0),
            new MailFolderInfo("Archives/2026", "2026", 1, FolderRole.None, true, 0, 4),
        };

        _cache.SaveFolders("a", folders);
        _cache.SaveFolders("b", [folders[0]]);

        Assert.Equal(folders, _cache.GetFolders("a"));
        Assert.Single(_cache.GetFolders("b"));
        Assert.Empty(_cache.GetFolders("c"));
    }

    [Fact]
    public void Headers_are_kept_newest_first_and_updated_in_place()
    {
        _cache.SaveMessages("a", "INBOX", 5, [Header(1), Header(2), Header(3)]);
        _cache.SaveMessages("a", "INBOX", 5, [Header(3) with { IsRead = true }, Header(4)]);

        var messages = _cache.GetMessages("a", "INBOX", 0, 10);

        Assert.Equal([4u, 3u, 2u, 1u], messages.Select(m => m.Uid));
        Assert.True(messages[1].IsRead);
        Assert.Equal(Header(4), messages[0]);
        Assert.Equal([2u, 1u], _cache.GetMessages("a", "INBOX", 2, 10).Select(m => m.Uid));
    }

    [Fact]
    public void Headers_can_be_filtered_on_read_or_unread()
    {
        _cache.SaveMessages("a", "INBOX", 5, [Header(1), Header(2) with { IsRead = true }, Header(3), Header(4) with { IsRead = true }]);

        Assert.Equal([3u, 1u], _cache.GetMessages("a", "INBOX", 0, 10, ReadFilter.Unread).Select(m => m.Uid));
        Assert.Equal([4u, 2u], _cache.GetMessages("a", "INBOX", 0, 10, ReadFilter.Read).Select(m => m.Uid));
        Assert.Equal([2u], _cache.GetMessages("a", "INBOX", 1, 10, ReadFilter.Read).Select(m => m.Uid));
        Assert.Equal(4, _cache.GetMessages("a", "INBOX", 0, 10, ReadFilter.All).Count);
    }

    [Fact]
    public void A_new_uidvalidity_drops_the_old_headers()
    {
        _cache.SaveMessages("a", "INBOX", 5, [Header(1), Header(2)]);

        _cache.SaveMessages("a", "INBOX", 6, [Header(10)]);

        Assert.Equal([10u], _cache.GetMessages("a", "INBOX", 0, 10).Select(m => m.Uid));
    }

    [Fact]
    public void Mails_deleted_from_another_device_leave_the_cache_when_their_page_is_read_again()
    {
        _cache.SaveMessages("a", "INBOX", 1, [.. Enumerable.Range(1, 6).Select(i => Header((uint)i))]);

        // Page la plus récente : le 5 n'est plus sur le serveur. Le 9 est arrivé juste après la lecture (UIDNEXT 7) : gardé.
        _cache.SaveMessages("a", "INBOX", 1, [Header(9)]);
        _cache.SavePage("a", "INBOX", new MessagePage(1, 4, [Header(6), Header(4)]) { UidNext = 7 });
        Assert.Equal([9u, 6u, 4u, 3u, 2u, 1u], _cache.GetMessages("a", "INBOX", 0, 10).Select(m => m.Uid));

        // Page suivante, la dernière : seul le 2 reste (le 3, entre les deux pages, et le 1 supprimés ailleurs).
        _cache.SavePage("a", "INBOX", new MessagePage(1, 3, [Header(2)]) { UidNext = 7 }, skip: 2, olderThan: 4);
        Assert.Equal([9u, 6u, 4u, 2u], _cache.GetMessages("a", "INBOX", 0, 10).Select(m => m.Uid));

        // Une page filtrée ne prouve rien sur les autres mails ; un dossier vidé ailleurs se vide ici.
        _cache.SavePage("a", "INBOX", new MessagePage(1, 1, [Header(6)]) { UidNext = 10 }, filter: ReadFilter.Unread);
        Assert.Equal(4, _cache.GetMessages("a", "INBOX", 0, 10).Count);
        _cache.SavePage("a", "INBOX", new MessagePage(1, 0, []) { UidNext = 10 });
        Assert.Empty(_cache.GetMessages("a", "INBOX", 0, 10));
        Assert.Empty(_cache.Search("Objet", 10));
    }

    [Fact]
    public void Server_states_update_the_flags_and_drop_what_the_server_no_longer_has()
    {
        _cache.SaveMessages("a", "INBOX", 7, [Header(1), Header(2), Header(3)]);

        var gone = _cache.ApplyStates("a", "INBOX", [1, 2, 3], new FolderStates(7, [new MessageState(1, true, true), new MessageState(3, false, false)]));

        Assert.Equal([2u], gone);
        var kept = _cache.GetMessages("a", "INBOX", 0, 10);
        Assert.Equal([3u, 1u], kept.Select(m => m.Uid));
        Assert.True(kept[1] is { IsRead: true, IsFlagged: true });

        // Dossier renuméroté par le serveur : plus aucun UID connu ne vaut.
        Assert.Equal([1u, 3u], _cache.ApplyStates("a", "INBOX", [1, 3], new FolderStates(8, [new MessageState(1, true, true)])).Order());
        Assert.Empty(_cache.GetMessages("a", "INBOX", 0, 10));
    }

    [Fact]
    public void Removing_an_account_or_clearing_loses_nothing_that_the_server_does_not_have()
    {
        _cache.SaveFolders("a", [new MailFolderInfo("INBOX", "INBOX", 0, FolderRole.Inbox, true, 0, 1)]);
        _cache.SaveMessages("a", "INBOX", 1, [Header(1)]);
        _cache.SaveMessages("b", "INBOX", 1, [Header(1)]);

        _cache.RemoveAccount("a");
        Assert.Empty(_cache.GetFolders("a"));
        Assert.Empty(_cache.GetMessages("a", "INBOX", 0, 10));
        Assert.Single(_cache.GetMessages("b", "INBOX", 0, 10));

        _cache.Clear();
        Assert.False(File.Exists(_cache.FilePath));
        Assert.Empty(_cache.GetMessages("b", "INBOX", 0, 10));
        _cache.SaveMessages("b", "INBOX", 1, [Header(2)]);
        Assert.Single(_cache.GetMessages("b", "INBOX", 0, 10));
    }

    [Fact]
    public void A_broken_or_older_file_is_simply_recreated()
    {
        Directory.CreateDirectory(Path.GetDirectoryName(_cache.FilePath)!);
        File.WriteAllText(_cache.FilePath, "pas une base SQLite, mais du texte assez long pour ressembler à un fichier");

        _cache.SaveMessages("a", "INBOX", 1, [Header(1)]);

        Assert.Single(_cache.GetMessages("a", "INBOX", 0, 10));
    }

    [Fact]
    public void Search_combines_words_sender_days_and_attachments()
    {
        static DateTimeOffset Noon(int day) => new(DateTime.SpecifyKind(new DateTime(2026, 12, day, 12, 0, 0), DateTimeKind.Local));
        _cache.SaveMessages("a", "INBOX", 1,
        [
            new MessageHeader(1, "Facture de gaz", "EDF", "facture@example.org", Noon(1), true, false, 10) { HasAttachments = true },
            new MessageHeader(2, "Facture d'eau", "Mairie de Lyon", "eau@example.org", Noon(10), true, false, 10) { HasAttachments = true, MessageId = "m2", Thread = "m0 m1", IsAnswered = true, IsForwarded = true, Preview = "Bonjour" },
            new MessageHeader(3, "Léa et la mairie", "Hugo", "hugo@example.org", Noon(11), true, false, 10),
        ]);
        uint[] Find(MailSearch search) => [.. _cache.Search(search, 10).Select(h => h.Header.Uid)];

        Assert.Equal([2u], Find(new MailSearch { From = "mairie" }));
        Assert.Equal([3u, 2u], Find(new MailSearch { Text = "mairie" }));
        Assert.Equal([2u, 1u], Find(new MailSearch { WithAttachment = true }));
        Assert.Equal([1u], Find(new MailSearch { Text = "facture", From = "example edf", Until = new DateOnly(2026, 12, 9) }));
        Assert.Equal([3u, 2u], Find(new MailSearch { Since = new DateOnly(2026, 12, 10), Until = new DateOnly(2026, 12, 11) }));
        Assert.Empty(Find(new MailSearch { From = "\" OR sender : *" }));
        Assert.Empty(Find(new MailSearch()));

        // Un en-tête relu sans aperçu ni conversation (réception en direct) ne les efface pas.
        _cache.SaveMessages("a", "INBOX", 1, [new MessageHeader(2, "Facture d'eau", "Mairie de Lyon", "eau@example.org", Noon(10), true, false, 10) { HasAttachments = true, IsAnswered = true, IsForwarded = true }]);
        var kept = _cache.GetMessages("a", "INBOX", 1, 1).Single();
        Assert.Equal(("Bonjour", "m2", "m0 m1", true, true), (kept.Preview, kept.MessageId, kept.Thread, kept.IsAnswered, kept.IsForwarded));
    }

    [Fact]
    public void A_read_mail_is_kept_whole_and_leaves_with_its_header()
    {
        _cache.SaveMessages("a", "INBOX", 1, [Header(1), Header(2)]);
        _cache.SaveContent("a", "INBOX", 1, "Mail 1"u8.ToArray());
        _cache.SaveContent("a", "INBOX", 2, "Mail 2"u8.ToArray());
        _cache.SaveContent("a", "INBOX", 9, "Inconnu"u8.ToArray());

        Assert.Equal("Mail 1"u8.ToArray(), _cache.GetContent("a", "INBOX", 1));
        Assert.Null(_cache.GetContent("a", "INBOX", 9));
        Assert.Null(_cache.GetContent("b", "INBOX", 1));

        // Lu, étoile : le contenu reste ; supprimé, ou dossier renuméroté : il part.
        _cache.SaveMessages("a", "INBOX", 1, [Header(1) with { IsRead = true }]);
        Assert.NotNull(_cache.GetContent("a", "INBOX", 1));
        _cache.RemoveMessage("a", "INBOX", 1);
        Assert.Null(_cache.GetContent("a", "INBOX", 1));
        _cache.SaveMessages("a", "INBOX", 2, [Header(2)]);
        Assert.Null(_cache.GetContent("a", "INBOX", 2));
    }

    [Fact]
    public void Kept_mails_have_a_limit_and_the_least_recently_read_make_room()
    {
        var cache = new MailCache(_temp.File("petit.db")) { MaxContentSize = 60, MaxContentTotal = 100 };
        cache.SaveMessages("a", "INBOX", 1, [Header(1), Header(2), Header(3), Header(4)]);
        cache.SaveContent("a", "INBOX", 1, new byte[40]);
        cache.SaveContent("a", "INBOX", 2, new byte[40]);
        Assert.NotNull(cache.GetContent("a", "INBOX", 1));

        cache.SaveContent("a", "INBOX", 3, new byte[40]);
        cache.SaveContent("a", "INBOX", 4, new byte[61]);

        Assert.NotNull(cache.GetContent("a", "INBOX", 1));
        Assert.Null(cache.GetContent("a", "INBOX", 2));
        Assert.NotNull(cache.GetContent("a", "INBOX", 3));
        Assert.Null(cache.GetContent("a", "INBOX", 4));
    }

    /// <summary>Base écrite par Quai Mail 0.14.0 (schéma 2) : dossiers, en-têtes et texte déjà indexé restent.</summary>
    [Fact]
    public void The_cache_of_the_previous_version_is_upgraded_without_losing_anything()
    {
        Directory.CreateDirectory(Path.GetDirectoryName(_cache.FilePath)!);
        using (var connection = new SqliteConnection($"Data Source={_cache.FilePath};Pooling=False"))
        {
            connection.Open();
            using var command = connection.CreateCommand();
            command.CommandText = """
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
                PRAGMA user_version = 2;
                INSERT INTO folders VALUES ('a', 'INBOX', 'INBOX', 0, 1, 1, 3, 4, 0);
                INSERT INTO messages VALUES ('a', 'INBOX', 7, 5, 'Devis', 'Léa', 'lea@example.org', 1764057600000, 1, 1, 900, 'Léa lea@example.org', 'texte sur la véranda');
                """;
            command.ExecuteNonQuery();
        }

        Assert.Equal([new MailFolderInfo("INBOX", "INBOX", 0, FolderRole.Inbox, true, 3, 4)], _cache.GetFolders("a"));
        var kept = Assert.Single(_cache.GetMessages("a", "INBOX", 0, 10));
        Assert.Equal(new MessageHeader(7, "Devis", "Léa", "lea@example.org", DateTimeOffset.FromUnixTimeMilliseconds(1764057600000), true, true, 900), kept);
        Assert.Equal(7u, Assert.Single(_cache.Search("veranda", 10)).Header.Uid);

        // Et la nouvelle version marche dessus : contenu gardé, recherche à jour, effacement complet.
        _cache.SaveContent("a", "INBOX", 7, "Mail"u8.ToArray());
        Assert.NotNull(_cache.GetContent("a", "INBOX", 7));
        _cache.IndexBody("a", "INBOX", 7, "pergola");
        Assert.Empty(_cache.Search("veranda", 10));
        Assert.Single(_cache.Search("pergola", 10));
        _cache.RemoveMessage("a", "INBOX", 7);
        Assert.Empty(_cache.Search("pergola", 10));
        Assert.Null(_cache.GetContent("a", "INBOX", 7));
    }

    [Fact]
    public void Folders_that_disappeared_take_their_headers_with_them()
    {
        _cache.SaveFolders("a", [new MailFolderInfo("Ancien", "Ancien", 0, FolderRole.None, true, 0, 1)]);
        _cache.SaveMessages("a", "Ancien", 1, [Header(1)]);

        _cache.SaveFolders("a", [new MailFolderInfo("INBOX", "INBOX", 0, FolderRole.Inbox, true, 0, 0)]);

        Assert.Empty(_cache.GetMessages("a", "Ancien", 0, 10));
    }

    private static MessageHeader Header(uint uid) =>
        new(uid, $"Objet {uid}", "Bob", "bob@example.org", new DateTimeOffset(2026, 11, 1, 8, 0, 0, TimeSpan.Zero).AddHours(uid), false, uid == 2, 1000 + uid);
}
