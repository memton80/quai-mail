using System.Globalization;
using System.Text;

namespace QuaiMail.Core.Mail;

/// <summary>
/// Dossiers particuliers (Brouillons, Envoyés, Archives, Indésirables, Corbeille) d'un serveur qui n'annonce pas leur rôle
/// (extension SPECIAL-USE absente) : reconnus à leur nom courant, en français, en anglais et dans quelques langues
/// voisines. Un rôle annoncé par le serveur l'emporte toujours, et un rôle ne va qu'à un seul dossier.
/// </summary>
public static class SpecialFolders
{
    /// <summary>Noms courants, sans accents ni majuscules, du plus au moins probable.</summary>
    private static readonly (FolderRole Role, string[] Names)[] KnownNames =
    [
        (FolderRole.Drafts, ["drafts", "brouillons", "draft", "brouillon", "draft messages", "entwurfe", "borradores", "bozze", "concepten", "rascunhos"]),
        (FolderRole.Sent,
        [
            "sent", "envoyes", "sent items", "elements envoyes", "sent messages", "messages envoyes", "sent mail", "sent-mail", "courrier envoye",
            "courriers envoyes", "objets envoyes", "gesendet", "gesendete elemente", "gesendete objekte", "enviados", "elementos enviados",
            "posta inviata", "inviata", "verzonden items",
        ]),
        (FolderRole.Archive, ["archive", "archives", "archiv", "archivos", "archivio", "archief"]),
        (FolderRole.Junk,
        [
            "junk", "spam", "indesirables", "courrier indesirable", "junk e-mail", "junk email", "junk mail", "indesirable", "pourriel", "pourriels",
            "bulk mail", "bulk", "spamverdacht", "junk-e-mail", "correo no deseado", "posta indesiderata", "ongewenste e-mail",
        ]),
        (FolderRole.Trash,
        [
            "trash", "corbeille", "deleted items", "elements supprimes", "deleted messages", "messages supprimes", "deleted", "courrier supprime",
            "poubelle", "bin", "papierkorb", "geloschte elemente", "geloschte objekte", "papelera", "elementos eliminados", "cestino",
            "posta eliminata", "verwijderde items", "prullenbak",
        ]),
    ];

    /// <summary>
    /// Donne leur rôle aux dossiers que le serveur n'a pas annoncés, et ramène à la racine ceux d'un serveur qui range tout
    /// sous la boîte de réception (« INBOX.Trash »).
    /// </summary>
    public static List<MailFolderInfo> Complete(IReadOnlyList<MailFolderInfo> folders)
    {
        var result = Flatten(folders);
        foreach (var (role, names) in KnownNames)
        {
            if (result.Any(f => f.Role == role && f.CanSelect))
            {
                continue;
            }

            var found = names
                .Select(name => result.FindIndex(f => f.Role == FolderRole.None && f.CanSelect && IsNearRoot(f) && Simplify(f.Name) == name))
                .FirstOrDefault(index => index >= 0, -1);
            if (found >= 0)
            {
                result[found] = result[found] with { Role = role };
            }
        }

        return result;
    }

    /// <summary>
    /// À la racine, ou juste sous la boîte de réception ou le dossier conteneur de Gmail : plus bas, c'est un dossier de
    /// l'utilisateur (« Clients/Corbeille »), jamais la corbeille du compte.
    /// </summary>
    private static bool IsNearRoot(MailFolderInfo folder)
    {
        if (folder.Depth == 0)
        {
            return true;
        }

        var parent = folder.FullName.Length > folder.Name.Length + 1 ? folder.FullName[..^(folder.Name.Length + 1)] : string.Empty;
        return parent.Equals("INBOX", StringComparison.OrdinalIgnoreCase) || parent is "[Gmail]" or "[Google Mail]";
    }

    private static List<MailFolderInfo> Flatten(IReadOnlyList<MailFolderInfo> folders)
    {
        static bool IsInbox(MailFolderInfo f) => f.FullName.Equals("INBOX", StringComparison.OrdinalIgnoreCase);
        static bool IsUnderInbox(MailFolderInfo f) =>
            f.FullName.Length > 6 && f.FullName.StartsWith("INBOX", StringComparison.OrdinalIgnoreCase) && f.FullName[5] is '.' or '/' or '\\' && f.Depth > 0;

        var others = folders.Where(f => !IsInbox(f)).ToList();
        return others.Count > 0 && others.All(IsUnderInbox)
            ? [.. folders.Select(f => IsInbox(f) ? f : f with { Depth = f.Depth - 1 })]
            : [.. folders];
    }

    /// <summary>Minuscules, sans accents.</summary>
    private static string Simplify(string name)
    {
        var builder = new StringBuilder(name.Length);
        foreach (var c in name.Trim().Normalize(NormalizationForm.FormD))
        {
            if (CharUnicodeInfo.GetUnicodeCategory(c) != UnicodeCategory.NonSpacingMark)
            {
                builder.Append(char.ToLowerInvariant(c));
            }
        }

        return builder.ToString();
    }
}
