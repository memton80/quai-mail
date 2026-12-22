namespace QuaiMail.Core.Services;

/// <summary>Sélecteurs de fichiers de Windows (implémentés par l'application).</summary>
public interface IFileDialogs
{
    /// <summary>Emplacement où enregistrer un fichier ; <c>null</c> si l'utilisateur annule.</summary>
    Task<string?> PickSaveLocationAsync(string suggestedFileName);

    /// <summary>Dossier où enregistrer plusieurs fichiers ; <c>null</c> si l'utilisateur annule.</summary>
    Task<string?> PickFolderAsync();

    /// <summary>Image à placer dans un message ; <c>null</c> si l'utilisateur annule.</summary>
    Task<string?> PickImageAsync();

    /// <summary>Sauvegarde des réglages à restaurer (.json) ; <c>null</c> si l'utilisateur annule.</summary>
    Task<string?> PickBackupFileAsync();

    /// <summary>Fichiers à joindre à un message ; liste vide si l'utilisateur annule.</summary>
    Task<IReadOnlyList<string>> PickFilesToAttachAsync();

    /// <summary>Fichier de clé OpenPGP à importer (.asc, .gpg, .key, .pgp) ; <c>null</c> si l'utilisateur annule.</summary>
    Task<string?> PickKeyFileAsync();
}
