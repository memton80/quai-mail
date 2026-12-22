using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;
using QuaiMail.Core.Accounts;

namespace QuaiMail.Core.Tests.Support;

/// <summary>Un mail du faux serveur.</summary>
public sealed record FakeMessage(uint Uid, string Subject, string FromName, string FromAddress, DateTimeOffset Date, bool Seen = false, bool Flagged = false, int Size = 1200)
{
    public bool Deleted { get; init; }

    public bool Draft { get; init; }

    public bool Answered { get; init; }

    /// <summary>Mots-clés (« $Forwarded »…).</summary>
    public string[] Keywords { get; init; } = [];

    /// <summary>Mail complet (MIME) ; à défaut, un simple mail texte est fabriqué.</summary>
    public byte[]? Raw { get; init; }

    public byte[] Mime() => Raw ?? Encoding.UTF8.GetBytes(
        $"From: \"{FromName}\" <{FromAddress}>\r\nTo: alice@example.org\r\nSubject: {Subject}\r\nDate: {Date:R}\r\nMIME-Version: 1.0\r\nContent-Type: text/plain; charset=utf-8\r\n\r\nCorps du message {Uid}.\r\n");
}

/// <summary>Un dossier du faux serveur.</summary>
public sealed class FakeFolder(string name, params string[] attributes)
{
    public string Name { get; set; } = name;

    public string[] Attributes { get; } = attributes;

    public uint UidValidity { get; set; } = 1;

    public List<FakeMessage> Messages { get; } = [];

    public bool CanSelect => !Attributes.Contains(@"\Noselect");
}

/// <summary>
/// Faux serveur IMAP4rev1 minimal, sur 127.0.0.1 : de quoi se connecter (TLS ou STARTTLS), s'identifier (AUTHENTICATE
/// PLAIN ou LOGIN), lister les dossiers avec leur état, ouvrir un dossier en lecture seule et lire des en-têtes
/// (ENVELOPE, FLAGS, UID, INTERNALDATE, RFC822.SIZE). Toute commande d'écriture est refusée et notée.
/// </summary>
public sealed partial class FakeImapServer : FakeServer
{
    private const char Separator = '/';

    public FakeImapServer(MailSecurity security = MailSecurity.SslOnConnect)
        : base(security)
    {
    }

    public string UserName { get; set; } = "alice@example.org";

    public string Password { get; set; } = "mot de passe de test";

    /// <summary>Jeton d'accès accepté (XOAUTH2), comme le fournirait Google ou Microsoft.</summary>
    public string AccessToken { get; set; } = "jeton-d-acces-de-test";

    public List<FakeFolder> Folders { get; } = [];

    /// <summary>Annonce IDLE (sinon le client doit interroger le serveur de lui-même).</summary>
    public bool SupportsIdle { get; set; } = true;

    /// <summary>Annonce UIDPLUS ; sinon : pas d'UID donné après APPEND, pas d'UID EXPUNGE, seulement EXPUNGE (général).</summary>
    public bool SupportsUidPlus { get; set; } = true;

    /// <summary>Annonce MOVE ; sinon le client copie puis efface.</summary>
    public bool SupportsMove { get; set; } = true;

    private readonly List<(Connection Connection, FakeFolder Folder)> _idlers = [];

    /// <summary>Nombre de connexions en IDLE en ce moment.</summary>
    public int Idling
    {
        get
        {
            lock (_idlers)
            {
                return _idlers.Count;
            }
        }
    }

    /// <summary>Un nouveau mail arrive : ajouté au dossier, et annoncé (EXISTS) aux connexions en IDLE sur ce dossier.</summary>
    public async Task DeliverAsync(string folderName, FakeMessage message)
    {
        var folder = Folder(folderName);
        List<Connection> listeners;
        lock (_idlers)
        {
            folder.Messages.Add(message);
            listeners = [.. _idlers.Where(i => i.Folder == folder).Select(i => i.Connection)];
        }

        foreach (var connection in listeners)
        {
            try
            {
                await connection.WriteAsync($"* {folder.Messages.Count} EXISTS\r\n", CancellationToken.None);
            }
            catch (Exception)
            {
                // Connexion déjà coupée.
            }
        }
    }

    /// <summary>Un mail change depuis un autre appareil (lu, étoile…), ou est supprimé (<c>null</c>) : annoncé aux connexions en IDLE.</summary>
    public async Task ChangeAsync(string folderName, uint uid, Func<FakeMessage, FakeMessage?> change)
    {
        var folder = Folder(folderName);
        List<Connection> listeners;
        string line;
        lock (_idlers)
        {
            var index = folder.Messages.FindIndex(m => m.Uid == uid);
            if (change(folder.Messages[index]) is { } changed)
            {
                folder.Messages[index] = changed;
                line = $"* {index + 1} FETCH (FLAGS ({(changed.Seen ? "\\Seen " : string.Empty)}{(changed.Flagged ? "\\Flagged" : string.Empty)}))\r\n".Replace(" ))", "))", StringComparison.Ordinal);
            }
            else
            {
                folder.Messages.RemoveAt(index);
                line = $"* {index + 1} EXPUNGE\r\n";
            }

            listeners = [.. _idlers.Where(i => i.Folder == folder).Select(i => i.Connection)];
        }

        foreach (var connection in listeners)
        {
            await connection.WriteAsync(line, CancellationToken.None);
        }
    }

    public FakeFolder Folder(string name) => Folders.Single(f => f.Name == name);

    /// <summary>Remplit un dossier de <paramref name="count"/> mails (UID 1 à count, du plus ancien au plus récent).</summary>
    public static void Fill(FakeFolder folder, int count, DateTimeOffset newest)
    {
        for (var i = 1; i <= count; i++)
        {
            folder.Messages.Add(new FakeMessage((uint)i, $"Message {i}", $"Expéditeur {i}", $"expediteur{i}@example.org", newest.AddHours(i - count), Seen: i % 3 == 0));
        }
    }

    protected override async Task ServeAsync(Connection connection, CancellationToken cancellationToken)
    {
        var authenticated = false;
        FakeFolder? selected = null;
        await connection.WriteAsync($"* OK [CAPABILITY {Capabilities(connection, authenticated)}] Faux serveur IMAP prêt\r\n", cancellationToken);

        while (await ReadCommandAsync(connection, cancellationToken) is { } line)
        {
            var space = line.IndexOf(' ');
            if (space <= 0)
            {
                await connection.WriteAsync("* BAD Commande vide\r\n", cancellationToken);
                continue;
            }

            var tag = line[..space];
            var rest = line[(space + 1)..];
            var args = Tokenize(rest);
            var command = args.Count > 0 ? args[0].ToUpperInvariant() : string.Empty;
            if (command == "UID" && args.Count > 1)
            {
                command = "UID " + args[1].ToUpperInvariant();
                args.RemoveAt(0);
            }

            Record(command is "LOGIN" or "AUTHENTICATE" ? command : rest);
            switch (command)
            {
                case "CAPABILITY":
                    await connection.WriteAsync($"* CAPABILITY {Capabilities(connection, authenticated)}\r\n{tag} OK CAPABILITY terminé\r\n", cancellationToken);
                    break;

                case "STARTTLS" when !connection.IsTls:
                    await connection.WriteAsync($"{tag} OK Début de TLS\r\n", cancellationToken);
                    await connection.StartTlsAsync(cancellationToken);
                    break;

                case "NOOP":
                case "CHECK":
                    await connection.WriteAsync($"{tag} OK NOOP terminé\r\n", cancellationToken);
                    break;

                case "LOGOUT":
                    await connection.WriteAsync($"* BYE Au revoir\r\n{tag} OK LOGOUT terminé\r\n", cancellationToken);
                    return;

                case "LOGIN" when connection.IsTls:
                    authenticated = args.Count >= 3 && args[1] == UserName && args[2] == Password;
                    await connection.WriteAsync(authenticated ? $"{tag} OK [CAPABILITY {Capabilities(connection, true)}] Connecté\r\n" : $"{tag} NO [AUTHENTICATIONFAILED] Identifiants refusés\r\n", cancellationToken);
                    break;

                case "AUTHENTICATE" when connection.IsTls && args.Count >= 2 && args[1].Equals("PLAIN", StringComparison.OrdinalIgnoreCase):
                    var response = args.Count >= 3 ? args[2] : null;
                    if (response is null)
                    {
                        await connection.WriteAsync("+ \r\n", cancellationToken);
                        response = await connection.ReadLineAsync(cancellationToken) ?? string.Empty;
                    }

                    authenticated = CheckPlain(response);
                    await connection.WriteAsync(authenticated ? $"{tag} OK [CAPABILITY {Capabilities(connection, true)}] Connecté\r\n" : $"{tag} NO [AUTHENTICATIONFAILED] Identifiants refusés\r\n", cancellationToken);
                    break;

                case "AUTHENTICATE" when connection.IsTls && args.Count >= 2 && args[1].Equals("XOAUTH2", StringComparison.OrdinalIgnoreCase):
                    var bearer = args.Count >= 3 ? args[2] : null;
                    if (bearer is null)
                    {
                        await connection.WriteAsync("+ \r\n", cancellationToken);
                        bearer = await connection.ReadLineAsync(cancellationToken) ?? string.Empty;
                    }

                    authenticated = CheckBearer(bearer, UserName, AccessToken);
                    await connection.WriteAsync(authenticated ? $"{tag} OK [CAPABILITY {Capabilities(connection, true)}] Connecté\r\n" : $"{tag} NO [AUTHENTICATIONFAILED] Jeton refusé\r\n", cancellationToken);
                    break;

                case "LIST" or "LSUB" when authenticated && args.Count >= 3:
                    await connection.WriteAsync(List(command, args[1], args[2]) + $"{tag} OK {command} terminé\r\n", cancellationToken);
                    break;

                case "STATUS" when authenticated && args.Count >= 2 && Find(args[1]) is { } statusFolder:
                    var unseen = statusFolder.Messages.Count(m => !m.Seen);
                    await connection.WriteAsync($"* STATUS {Quote(statusFolder.Name)} (MESSAGES {statusFolder.Messages.Count} UNSEEN {unseen})\r\n{tag} OK STATUS terminé\r\n", cancellationToken);
                    break;

                case "EXAMINE" or "SELECT" when authenticated && args.Count >= 2 && Find(args[1]) is { CanSelect: true } folder:
                    selected = folder;
                    var next = folder.Messages.Count == 0 ? 1 : folder.Messages.Max(m => m.Uid) + 1;
                    await connection.WriteAsync(
                        "* FLAGS (\\Answered \\Flagged \\Deleted \\Seen \\Draft)\r\n"
                        + $"* {folder.Messages.Count} EXISTS\r\n* 0 RECENT\r\n"
                        + $"* OK [UIDVALIDITY {folder.UidValidity}] UID valides\r\n* OK [UIDNEXT {next}] UID suivant\r\n"
                        + $"{tag} OK [{(command == "SELECT" ? "READ-WRITE" : "READ-ONLY")}] {command} terminé\r\n",
                        cancellationToken);
                    break;

                case "FETCH" or "UID FETCH" when selected is not null && args.Count >= 3:
                    await FetchAsync(connection, selected, args[1], command == "UID FETCH", rest, cancellationToken);
                    await connection.WriteAsync($"{tag} OK {command} terminé\r\n", cancellationToken);
                    break;

                case "UID STORE" when selected is not null && args.Count >= 4:
                    Store(selected, args[1], args[2], args[3]);
                    await connection.WriteAsync($"{tag} OK UID STORE terminé\r\n", cancellationToken);
                    break;

                case "APPEND" when authenticated && args.Count >= 3 && Find(args[1]) is { } target:
                    var appended = Append(target, args);
                    await connection.WriteAsync($"{tag} OK {(SupportsUidPlus ? $"[APPENDUID {target.UidValidity} {appended}] " : string.Empty)}APPEND terminé\r\n", cancellationToken);
                    break;

                case "CREATE" when authenticated && args.Count >= 2:
                    var exists = Find(args[1]) is not null;
                    if (!exists)
                    {
                        Folders.Add(new FakeFolder(args[1]));
                    }

                    await connection.WriteAsync(exists ? $"{tag} NO [ALREADYEXISTS] Ce dossier existe déjà\r\n" : $"{tag} OK CREATE terminé\r\n", cancellationToken);
                    break;

                case "RENAME" when authenticated && args.Count >= 3:
                    var renamed = Find(args[1]) is not null && Find(args[2]) is null;
                    foreach (var moving in Folders.Where(f => renamed && (f.Name == args[1] || f.Name.StartsWith(args[1] + Separator, StringComparison.Ordinal))))
                    {
                        moving.Name = args[2] + moving.Name[args[1].Length..];
                    }

                    await connection.WriteAsync($"{tag} {(renamed ? "OK" : "NO")} RENAME terminé\r\n", cancellationToken);
                    break;

                case "DELETE" when authenticated && args.Count >= 2:
                    // Comme un vrai serveur : les mails du dossier partent avec lui.
                    await connection.WriteAsync($"{tag} {(Folders.RemoveAll(f => f.Name == args[1]) == 1 ? "OK" : "NO")} DELETE terminé\r\n", cancellationToken);
                    break;

                case "SUBSCRIBE" or "UNSUBSCRIBE" when authenticated && args.Count >= 2:
                    await connection.WriteAsync($"{tag} OK {command} terminé\r\n", cancellationToken);
                    break;

                case "SEARCH" when selected is not null && args.Count >= 2:
                    // Sans « UID » : numéros d'ordre dans le dossier.
                    var byNumber = Criteria(args.Skip(1).ToList(), selected);
                    var numbers = selected.Messages.Select((m, i) => (Mail: m, Number: i + 1)).Where(p => byNumber(p.Mail)).Select(p => p.Number.ToString(CultureInfo.InvariantCulture));
                    await connection.WriteAsync($"* SEARCH {string.Join(' ', numbers)}\r\n{tag} OK SEARCH terminé\r\n", cancellationToken);
                    break;

                case "COPY" or "UID COPY" when selected is not null && args.Count >= 3 && Find(args[2]) is { } copyTo:
                    var copyMax = selected.Messages.Count == 0 ? 0 : selected.Messages.Max(m => m.Uid);
                    foreach (var copied in selected.Messages.Where((m, i) => command == "COPY" ? InSet(args[1], (uint)i + 1, (uint)selected.Messages.Count) : InSet(args[1], m.Uid, copyMax)).ToList())
                    {
                        copyTo.Messages.Add(copied with { Uid = NextUid(copyTo), Deleted = false });
                    }

                    await connection.WriteAsync($"{tag} OK {command} terminé\r\n", cancellationToken);
                    break;

                case "UID MOVE" when SupportsMove && selected is not null && args.Count >= 3 && Find(args[2]) is { } destination:
                    var moveMax = selected.Messages.Count == 0 ? 0 : selected.Messages.Max(m => m.Uid);
                    for (var i = selected.Messages.Count - 1; i >= 0; i--)
                    {
                        if (InSet(args[1], selected.Messages[i].Uid, moveMax))
                        {
                            var moved = selected.Messages[i];
                            destination.Messages.Add(moved with { Uid = NextUid(destination) });
                            selected.Messages.RemoveAt(i);
                            await connection.WriteAsync($"* {i + 1} EXPUNGE\r\n", cancellationToken);
                        }
                    }

                    await connection.WriteAsync($"{tag} OK UID MOVE terminé\r\n", cancellationToken);
                    break;

                case "IDLE" when selected is not null:
                    await connection.WriteAsync("+ En attente\r\n", cancellationToken);
                    lock (_idlers)
                    {
                        _idlers.Add((connection, selected));
                    }

                    try
                    {
                        while (await connection.ReadLineAsync(cancellationToken) is { } idleLine && !idleLine.Equals("DONE", StringComparison.OrdinalIgnoreCase))
                        {
                        }
                    }
                    finally
                    {
                        lock (_idlers)
                        {
                            _idlers.RemoveAll(i => i.Connection == connection);
                        }
                    }

                    await connection.WriteAsync($"{tag} OK IDLE terminé\r\n", cancellationToken);
                    break;

                case "UID SEARCH" when selected is not null && args.Count >= 2:
                    var matches = Criteria(args.Skip(1).ToList(), selected);
                    var found = selected.Messages.Where(matches).Select(m => m.Uid.ToString(CultureInfo.InvariantCulture));
                    await connection.WriteAsync($"* SEARCH {string.Join(' ', found)}\r\n{tag} OK UID SEARCH terminé\r\n", cancellationToken);
                    break;

                case "UID EXPUNGE" when SupportsUidPlus && selected is not null && args.Count >= 2:
                    var max = selected.Messages.Count == 0 ? 0 : selected.Messages.Max(m => m.Uid);
                    for (var i = selected.Messages.Count - 1; i >= 0; i--)
                    {
                        if (selected.Messages[i].Deleted && InSet(args[1], selected.Messages[i].Uid, max))
                        {
                            await connection.WriteAsync($"* {i + 1} EXPUNGE\r\n", cancellationToken);
                            selected.Messages.RemoveAt(i);
                        }
                    }

                    await connection.WriteAsync($"{tag} OK UID EXPUNGE terminé\r\n", cancellationToken);
                    break;

                case "EXPUNGE" when !SupportsUidPlus && selected is not null:
                    // Sans UIDPLUS, c'est la seule façon d'effacer : tous les mails marqués \Deleted partent, quel que soit qui les a marqués.
                    for (var i = selected.Messages.Count - 1; i >= 0; i--)
                    {
                        if (selected.Messages[i].Deleted)
                        {
                            await connection.WriteAsync($"* {i + 1} EXPUNGE\r\n", cancellationToken);
                            selected.Messages.RemoveAt(i);
                        }
                    }

                    await connection.WriteAsync($"{tag} OK EXPUNGE terminé\r\n", cancellationToken);
                    break;

                case "EXPUNGE" when selected is not null:
                    // Effacement général : noté (les tests vérifient qu'il n'est jamais demandé), puis refusé.
                    await connection.WriteAsync($"{tag} NO EXPUNGE général refusé par le faux serveur\r\n", cancellationToken);
                    break;

                case "CLOSE" or "UNSELECT" when selected is not null:
                    selected = null;
                    await connection.WriteAsync($"{tag} OK {command} terminé\r\n", cancellationToken);
                    break;

                default:
                    await connection.WriteAsync($"{tag} BAD Commande non prise en charge par le faux serveur\r\n", cancellationToken);
                    break;
            }
        }
    }

    private string Capabilities(Connection connection, bool authenticated) =>
        !connection.IsTls ? "IMAP4rev1 STARTTLS LOGINDISABLED"
        : authenticated ? $"IMAP4rev1 UNSELECT{(SupportsUidPlus ? " UIDPLUS" : string.Empty)}{(SupportsMove ? " MOVE" : string.Empty)}{(SupportsIdle ? " IDLE" : string.Empty)}"
        : "IMAP4rev1 AUTH=PLAIN AUTH=XOAUTH2 SASL-IR";

    /// <summary>XOAUTH2 : « user=… ^Aauth=Bearer … ^A^A » en base64.</summary>
    internal static bool CheckBearer(string base64, string user, string token)
    {
        try
        {
            var text = Encoding.UTF8.GetString(Convert.FromBase64String(base64.Trim()));
            return text == $"user={user}\u0001auth=Bearer {token}\u0001\u0001";
        }
        catch (FormatException)
        {
            return false;
        }
    }

    private bool CheckPlain(string base64)
    {
        try
        {
            var parts = Encoding.UTF8.GetString(Convert.FromBase64String(base64.Trim())).Split('\0');
            return parts.Length == 3 && parts[1] == UserName && parts[2] == Password;
        }
        catch (FormatException)
        {
            return false;
        }
    }

    private FakeFolder? Find(string name) =>
        Folders.FirstOrDefault(f => string.Equals(f.Name, name, f.Name.Equals("INBOX", StringComparison.OrdinalIgnoreCase) ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal));

    private string List(string command, string reference, string pattern)
    {
        var builder = new StringBuilder();
        var full = reference + pattern;
        if (full.Length == 0)
        {
            return $"* {command} (\\Noselect) \"{Separator}\" \"\"\r\n";
        }

        var regex = new Regex("^" + Regex.Escape(full).Replace(@"\*", ".*", StringComparison.Ordinal).Replace("%", $"[^{Separator}]*", StringComparison.Ordinal) + "$",
            RegexOptions.CultureInvariant);
        foreach (var folder in Folders)
        {
            if (regex.IsMatch(folder.Name) || (folder.Name == "INBOX" && regex.IsMatch("INBOX".ToUpperInvariant())) || string.Equals(full, folder.Name, StringComparison.OrdinalIgnoreCase) && folder.Name == "INBOX")
            {
                var children = Folders.Any(f => f.Name.StartsWith(folder.Name + Separator, StringComparison.Ordinal)) ? "\\HasChildren" : "\\HasNoChildren";
                var attributes = string.Join(' ', folder.Attributes.Append(children));
                builder.Append(CultureInfo.InvariantCulture, $"* {command} ({attributes}) \"{Separator}\" {Quote(folder.Name)}\r\n");
            }
        }

        return builder.ToString();
    }

    /// <summary>Serveur qui décrit mal la structure d'un mail (cela arrive) : la réponse est illisible.</summary>
    public bool BrokenStructure { get; set; }

    /// <summary>Réponses FETCH : drapeaux, dates, enveloppe, et ce qui est demandé en plus (structure, références, corps, début d'une partie).</summary>
    private async Task FetchAsync(Connection connection, FakeFolder folder, string set, bool byUid, string items, CancellationToken cancellationToken)
    {
        var max = folder.Messages.Count == 0 ? 0 : folder.Messages.Max(m => m.Uid);
        var sections = PartialSection().Matches(items);
        var whole = items.Contains("BODY.PEEK[]", StringComparison.OrdinalIgnoreCase) || items.Contains("BODY[]", StringComparison.OrdinalIgnoreCase);
        for (var index = 0; index < folder.Messages.Count; index++)
        {
            var message = folder.Messages[index];
            if (!InSet(set, byUid ? message.Uid : (uint)index + 1, byUid ? max : (uint)folder.Messages.Count))
            {
                continue;
            }

            using var line = new MemoryStream();
            void Text(string text) => line.Write(Encoding.UTF8.GetBytes(text));
            void Literal(string name, ReadOnlySpan<byte> bytes)
            {
                Text($" {name} {{{bytes.Length}}}\r\n");
                line.Write(bytes);
            }

            Text($"* {index + 1} FETCH (UID {message.Uid}");
            if (whole)
            {
                Literal("BODY[]", message.Mime());
            }
            else if (sections.Count > 0)
            {
                foreach (Match section in sections)
                {
                    var bytes = SectionOf(message, section.Groups[1].Value);
                    Literal($"BODY[{section.Groups[1].Value}]<0>", bytes.AsSpan(0, Math.Min(bytes.Length, int.Parse(section.Groups[2].Value, CultureInfo.InvariantCulture))));
                }
            }
            else
            {
                var mime = message.Raw is null ? null : MimeKit.MimeMessage.Load(new MemoryStream(message.Raw));
                var date = message.Date.ToString("ddd, dd MMM yyyy HH:mm:ss ", CultureInfo.InvariantCulture) + Offset(message.Date.Offset);
                var internalDate = message.Date.ToString("dd-MMM-yyyy HH:mm:ss ", CultureInfo.InvariantCulture) + Offset(message.Date.Offset);
                var at = message.FromAddress.IndexOf('@');
                var from = $"(({Quote(message.FromName)} NIL {Quote(message.FromAddress[..at])} {Quote(message.FromAddress[(at + 1)..])}))";
                var inReplyTo = mime?.InReplyTo is { Length: > 0 } parent ? Quote($"<{parent}>") : "NIL";
                Text($" FLAGS ({FlagsOf(message)}) INTERNALDATE \"{internalDate}\" RFC822.SIZE {message.Size} "
                    + $"ENVELOPE (\"{date}\" {Quote(EncodeWord(message.Subject))} {from} {from} {from} ((\"Alice\" NIL \"alice\" \"example.org\")) NIL NIL {inReplyTo} \"<{mime?.MessageId ?? message.Uid + "@example.org"}>\")");
                if (items.Contains("BODYSTRUCTURE", StringComparison.OrdinalIgnoreCase))
                {
                    Text(BrokenStructure ? " BODYSTRUCTURE (\"TEXT\" ((" : " BODYSTRUCTURE " + Structure((mime ?? MimeKit.MimeMessage.Load(new MemoryStream(message.Mime()))).Body!));
                }

                if (items.Contains("HEADER.FIELDS (REFERENCES)", StringComparison.OrdinalIgnoreCase))
                {
                    var references = mime?.Headers[MimeKit.HeaderId.References] is { Length: > 0 } ids ? $"References: {ids}\r\n\r\n" : "\r\n";
                    Literal("BODY[HEADER.FIELDS (REFERENCES)]", Encoding.UTF8.GetBytes(references));
                }
            }

            Text(")\r\n");
            await connection.WriteAsync(line.ToArray(), cancellationToken);
        }
    }

    private static string FlagsOf(FakeMessage message) => string.Join(' ', new[]
    {
        message.Seen ? "\\Seen" : null, message.Flagged ? "\\Flagged" : null, message.Deleted ? "\\Deleted" : null, message.Draft ? "\\Draft" : null,
        message.Answered ? "\\Answered" : null,
    }.OfType<string>().Concat(message.Keywords));

    /// <summary>BODYSTRUCTURE (RFC 3501) d'une partie, avec ses extensions (disposition, nom de fichier).</summary>
    private static string Structure(MimeKit.MimeEntity entity)
    {
        static string Parameters(IEnumerable<MimeKit.Parameter> parameters)
        {
            var list = parameters.Select(p => $"{Quote(p.Name)} {Quote(p.Value)}").ToList();
            return list.Count == 0 ? "NIL" : $"({string.Join(' ', list)})";
        }

        var type = entity.ContentType;
        var disposition = entity.ContentDisposition is { } shown ? $"({Quote(shown.Disposition)} {Parameters(shown.Parameters)})" : "NIL";
        switch (entity)
        {
            case MimeKit.Multipart multipart:
                return $"({string.Concat(multipart.Select(Structure))} {Quote(type.MediaSubtype)} {Parameters(type.Parameters)} {disposition} NIL NIL)";
            case MimeKit.MessagePart { Message: { } attached }:
                return $"(\"MESSAGE\" \"RFC822\" {Parameters(type.Parameters)} NIL NIL \"7BIT\" 100 (NIL {Quote(attached.Subject ?? string.Empty)} NIL NIL NIL NIL NIL NIL NIL NIL) {Structure(attached.Body!)} 10 NIL {disposition} NIL NIL)";
            default:
                var part = (MimeKit.MimePart)entity;
                var id = part.ContentId is { Length: > 0 } contentId ? Quote($"<{contentId}>") : "NIL";
                var encoding = part.ContentTransferEncoding == MimeKit.ContentEncoding.Base64 ? "BASE64" : part.ContentTransferEncoding == MimeKit.ContentEncoding.QuotedPrintable ? "QUOTED-PRINTABLE" : "8BIT";
                return $"({Quote(type.MediaType)} {Quote(type.MediaSubtype)} {Parameters(type.Parameters)} {id} NIL {Quote(encoding)} {part.Content?.Stream.Length ?? 0}{(part is MimeKit.TextPart ? " 1" : string.Empty)} NIL {disposition} NIL NIL)";
        }
    }

    /// <summary>Contenu (encodé) d'une partie désignée par son numéro (« 1.2 »), ou du corps entier (« TEXT »).</summary>
    private static byte[] SectionOf(FakeMessage message, string section)
    {
        var entity = MimeKit.MimeMessage.Load(new MemoryStream(message.Mime())).Body!;
        if (section != "TEXT")
        {
            foreach (var number in section.Split('.').Select(n => int.Parse(n, CultureInfo.InvariantCulture)))
            {
                entity = entity is MimeKit.Multipart multipart ? multipart[number - 1] : entity;
            }
        }

        using var content = new MemoryStream();
        (entity as MimeKit.MimePart)?.Content?.Stream.CopyTo(content);
        return content.ToArray();
    }

    [GeneratedRegex(@"BODY(?:\.PEEK)?\[([\d.]+|TEXT)\]<0\.(\d+)>", RegexOptions.IgnoreCase)]
    private static partial Regex PartialSection();

    /// <summary>APPEND dossier [(drapeaux)] [date] message : le mail est ajouté avec un nouvel UID.</summary>
    private static uint Append(FakeFolder folder, List<string> args)
    {
        var raw = args[^1];
        var flags = args.Skip(2).Take(args.Count - 3).FirstOrDefault(a => a.StartsWith('(')) ?? string.Empty;
        var bytes = Encoding.UTF8.GetBytes(raw);
        var mime = MimeKit.MimeMessage.Load(new MemoryStream(bytes));
        var from = mime.From.Mailboxes.FirstOrDefault();
        var uid = NextUid(folder);
        folder.Messages.Add(new FakeMessage(uid, mime.Subject ?? string.Empty, from?.Name ?? string.Empty, from?.Address ?? "inconnu@example.org", mime.Date,
            Seen: flags.Contains("\\Seen", StringComparison.OrdinalIgnoreCase), Size: bytes.Length)
        {
            Raw = bytes,
            Draft = flags.Contains("\\Draft", StringComparison.OrdinalIgnoreCase),
        });
        return uid;
    }

    private static uint NextUid(FakeFolder folder) => folder.Messages.Count == 0 ? 1 : folder.Messages.Max(m => m.Uid) + 1;

    /// <summary>Critères de SEARCH (RFC 3501) : tous doivent être vrais ; NOT, OR et parenthèses compris.</summary>
    private static Func<FakeMessage, bool> Criteria(IReadOnlyList<string> tokens, FakeFolder folder)
    {
        var max = folder.Messages.Count == 0 ? 0 : folder.Messages.Max(m => m.Uid);
        var at = 0;
        string Next() => tokens[at++];
        static bool Has(string text, string part) => text.Contains(part, StringComparison.OrdinalIgnoreCase);
        static string? HeaderOf(FakeMessage message, string name) => MimeKit.MimeMessage.Load(new MemoryStream(message.Mime())).Headers[name];
        DateTime Day() => DateTime.ParseExact(Next(), "d-MMM-yyyy", CultureInfo.InvariantCulture);

        Func<FakeMessage, bool> Key()
        {
            var key = Next();
            if (key.StartsWith('('))
            {
                return Criteria(Tokenize(key[1..^1]), folder);
            }

            switch (key.ToUpperInvariant())
            {
                case "CHARSET": Next(); return _ => true;
                case "ALL": return _ => true;
                case "SEEN": return m => m.Seen;
                case "UNSEEN": return m => !m.Seen;
                case "FLAGGED": return m => m.Flagged;
                case "UNFLAGGED": return m => !m.Flagged;
                case "DELETED": return m => m.Deleted;
                case "UNDELETED": return m => !m.Deleted;
                case "NOT": { var inner = Key(); return m => !inner(m); }
                case "OR": { var first = Key(); var second = Key(); return m => first(m) || second(m); }
                case "UID": { var set = Next(); return m => InSet(set, m.Uid, max); }
                case "SUBJECT": { var text = Next(); return m => Has(m.Subject, text); }
                case "FROM": { var text = Next(); return m => Has(m.FromName, text) || Has(m.FromAddress, text); }
                case "TO" or "CC" or "BCC": { var text = Next(); return m => Has(HeaderOf(m, key) ?? string.Empty, text); }
                case "BODY" or "TEXT": { var text = Next(); return m => Has(Encoding.UTF8.GetString(m.Mime()), text); }
                case "HEADER": { var name = Next(); var text = Next(); return m => HeaderOf(m, name) is { } value && Has(value, text); }
                case "SINCE" or "SENTSINCE": { var day = Day(); return m => m.Date.Date >= day; }
                case "BEFORE" or "SENTBEFORE": { var day = Day(); return m => m.Date.Date < day; }
                case "ON" or "SENTON": { var day = Day(); return m => m.Date.Date == day; }
                default: return m => InSet(key, (uint)folder.Messages.IndexOf(m) + 1, (uint)folder.Messages.Count);
            }
        }

        var all = new List<Func<FakeMessage, bool>>();
        while (at < tokens.Count)
        {
            all.Add(Key());
        }

        return m => all.All(matches => matches(m));
    }

    /// <summary>Change les drapeaux et ajoute des mots-clés ; ce qui n'est pas géré est ignoré.</summary>
    private static void Store(FakeFolder folder, string set, string action, string flags)
    {
        var max = folder.Messages.Count == 0 ? 0 : folder.Messages.Max(m => m.Uid);
        var add = action.StartsWith('+');
        var remove = action.StartsWith('-');
        for (var index = 0; index < folder.Messages.Count; index++)
        {
            var message = folder.Messages[index];
            if (!InSet(set, message.Uid, max))
            {
                continue;
            }

            var seen = flags.Contains("\\Seen", StringComparison.OrdinalIgnoreCase);
            var flagged = flags.Contains("\\Flagged", StringComparison.OrdinalIgnoreCase);
            var deleted = flags.Contains("\\Deleted", StringComparison.OrdinalIgnoreCase);
            folder.Messages[index] = message with
            {
                Seen = seen ? add || (!remove && message.Seen) : message.Seen,
                Flagged = flagged ? add || (!remove && message.Flagged) : message.Flagged,
                Deleted = deleted ? add || (!remove && message.Deleted) : message.Deleted,
                Answered = flags.Contains("\\Answered", StringComparison.OrdinalIgnoreCase) ? add : message.Answered,
                Keywords = add ? [.. message.Keywords.Union(flags.Trim('(', ')').Split(' ').Where(f => f.StartsWith('$')))] : message.Keywords,
            };
        }
    }

    private static bool InSet(string set, uint value, uint max)
    {
        foreach (var part in set.Split(','))
        {
            var bounds = part.Split(':');
            uint Parse(string s) => s == "*" ? max : uint.Parse(s, CultureInfo.InvariantCulture);
            var low = Parse(bounds[0]);
            var high = bounds.Length > 1 ? Parse(bounds[1]) : low;
            if (value >= Math.Min(low, high) && value <= Math.Max(low, high))
            {
                return true;
            }
        }

        return false;
    }

    private static string Offset(TimeSpan offset) =>
        (offset < TimeSpan.Zero ? "-" : "+") + offset.Duration().ToString("hhmm", CultureInfo.InvariantCulture);

    /// <summary>Objet non ASCII : mot encodé (RFC 2047), comme sur un vrai serveur.</summary>
    private static string EncodeWord(string text) =>
        text.All(char.IsAscii) ? text : $"=?utf-8?B?{Convert.ToBase64String(Encoding.UTF8.GetBytes(text))}?=";

    private static string Quote(string text) => "\"" + text.Replace("\\", "\\\\", StringComparison.Ordinal).Replace("\"", "\\\"", StringComparison.Ordinal) + "\"";

    /// <summary>Lit une commande, littéraux synchronisés compris (« {12} » : le serveur invite à envoyer la suite).</summary>
    private static async Task<string?> ReadCommandAsync(Connection connection, CancellationToken cancellationToken)
    {
        var builder = new StringBuilder();
        while (true)
        {
            var line = await connection.ReadLineAsync(cancellationToken);
            if (line is null)
            {
                return builder.Length == 0 ? null : builder.ToString();
            }

            var literal = LiteralSuffix().Match(line);
            if (!literal.Success)
            {
                return builder.Append(line).ToString();
            }

            builder.Append(line.AsSpan(0, literal.Index));
            var length = int.Parse(literal.Groups[1].Value, CultureInfo.InvariantCulture);
            if (!literal.Groups[2].Success)
            {
                await connection.WriteAsync("+ Prêt\r\n", cancellationToken);
            }

            var bytes = await connection.ReadBytesAsync(length, cancellationToken);
            builder.Append(Quote(Encoding.UTF8.GetString(bytes)));
        }
    }

    /// <summary>Atomes, chaînes entre guillemets, listes entre parenthèses (gardées telles quelles).</summary>
    private static List<string> Tokenize(string text)
    {
        var tokens = new List<string>();
        var i = 0;
        while (i < text.Length)
        {
            if (text[i] == ' ')
            {
                i++;
                continue;
            }

            if (text[i] == '"')
            {
                var value = new StringBuilder();
                i++;
                while (i < text.Length && text[i] != '"')
                {
                    if (text[i] == '\\' && i + 1 < text.Length)
                    {
                        i++;
                    }

                    value.Append(text[i++]);
                }

                i++;
                tokens.Add(value.ToString());
            }
            else if (text[i] == '(')
            {
                var depth = 0;
                var start = i;
                do
                {
                    depth += text[i] == '(' ? 1 : text[i] == ')' ? -1 : 0;
                    i++;
                }
                while (i < text.Length && depth > 0);
                tokens.Add(text[start..i]);
            }
            else
            {
                var start = i;
                while (i < text.Length && text[i] != ' ')
                {
                    i++;
                }

                tokens.Add(text[start..i]);
            }
        }

        return tokens;
    }

    [GeneratedRegex(@"\{(\d+)(\+)?\}$")]
    private static partial Regex LiteralSuffix();
}
