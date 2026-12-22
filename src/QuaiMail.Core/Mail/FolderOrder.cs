namespace QuaiMail.Core.Mail;

/// <summary>
/// Ordre d'affichage des dossiers : boîte de réception, brouillons, envoyés, archives, indésirables, corbeille, puis les
/// autres dossiers dans l'ordre alphabétique, chaque sous-dossier juste sous son parent.
/// </summary>
public static class FolderOrder
{
    public static List<MailFolderInfo> Sort(IEnumerable<MailFolderInfo> folders)
    {
        var left = folders.ToList();
        var sorted = new List<MailFolderInfo>(left.Count);
        foreach (var special in left.Where(f => f.Role != FolderRole.None && f.Depth == 0).OrderBy(f => (int)f.Role).ThenBy(f => f.FullName, StringComparer.CurrentCultureIgnoreCase).ToList())
        {
            // Ses sous-dossiers le suivent (« Archives », puis « Archives/2026 »).
            sorted.Add(special);
            sorted.AddRange(left.Where(f => IsUnder(f, special)).OrderBy(f => f.FullName, StringComparer.CurrentCultureIgnoreCase));
        }

        left.RemoveAll(sorted.Contains);
        return [.. sorted, .. left.OrderBy(f => f.FullName, StringComparer.CurrentCultureIgnoreCase)];
    }

    /// <summary>
    /// Sous-dossier affiché sous ce parent : son chemin le prolonge, d'autant de niveaux que son retrait (un serveur qui
    /// range tout sous « INBOX » a ses dossiers à la racine de l'affichage, pas sous la boîte de réception).
    /// </summary>
    private static bool IsUnder(MailFolderInfo folder, MailFolderInfo parent)
    {
        if (folder.FullName.Length <= parent.FullName.Length || !folder.FullName.StartsWith(parent.FullName, StringComparison.Ordinal))
        {
            return false;
        }

        var separator = folder.FullName[parent.FullName.Length];
        return separator is '/' or '.' or '\\'
            && folder.FullName.AsSpan(parent.FullName.Length).Count(separator) == folder.Depth - parent.Depth;
    }
}
