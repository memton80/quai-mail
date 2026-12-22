using System.Globalization;
using CommunityToolkit.Mvvm.ComponentModel;
using QuaiMail.Core.Mail;

namespace QuaiMail.Core.ViewModels;

/// <summary>Une ligne de la liste des mails (lu / non lu et étoile suivent les changements faits à la lecture).</summary>
public sealed partial class MessageItemViewModel : ObservableObject
{
    public MessageItemViewModel(string accountId, string folder, MessageHeader header, string noSubject, DateTimeOffset now)
    {
        AccountId = accountId;
        Folder = folder;
        Header = header;
        Subject = string.IsNullOrWhiteSpace(header.Subject) ? noSubject : header.Subject.Trim();
        DateText = ShortDate(header.Date, now);
    }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsRead))]
    [NotifyPropertyChangedFor(nameof(IsFlagged))]
    [NotifyPropertyChangedFor(nameof(IsAnswered))]
    [NotifyPropertyChangedFor(nameof(IsForwarded))]
    [NotifyPropertyChangedFor(nameof(HasAttachments))]
    [NotifyPropertyChangedFor(nameof(Preview))]
    [NotifyPropertyChangedFor(nameof(HasPreview))]
    public partial MessageHeader Header { get; set; }

    /// <summary>Aperçu montré (réglage).</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasPreview))]
    public partial bool ShowPreview { get; set; }

    /// <summary>Première ligne d'une conversation : son nombre de mails (0 : mail seul, ou ligne d'une conversation dépliée).</summary>
    [ObservableProperty]
    public partial int ConversationCount { get; set; }

    [ObservableProperty]
    public partial bool IsConversationExpanded { get; set; }

    /// <summary>Mail plus ancien d'une conversation dépliée : en retrait sous le premier.</summary>
    [ObservableProperty]
    public partial bool IsInConversation { get; set; }

    /// <summary>Un autre mail de cette conversation n'est pas lu.</summary>
    [ObservableProperty]
    public partial bool ConversationHasUnread { get; set; }

    /// <summary>Compte du mail (une recherche ou la boîte de réception unifiée mêlent plusieurs comptes).</summary>
    public string AccountId { get; }

    /// <summary>Dossier du mail.</summary>
    public string Folder { get; }

    public uint Uid => Header.Uid;

    /// <summary>Ce qui désigne ce mail, quel que soit son état.</summary>
    internal (string AccountId, string Folder, uint Uid) Key => (AccountId, Folder, Uid);

    public string Sender => Header.Sender;

    public string Subject { get; }

    public string DateText { get; }

    public bool IsRead => Header.IsRead;

    public bool IsFlagged => Header.IsFlagged;

    /// <summary>Une réponse est partie, d'ici ou d'un autre logiciel.</summary>
    public bool IsAnswered => Header.IsAnswered;

    /// <summary>Mail transféré, d'ici ou d'un autre logiciel.</summary>
    public bool IsForwarded => Header.IsForwarded;

    /// <summary>Trombone.</summary>
    public bool HasAttachments => Header.HasAttachments;

    /// <summary>Début du texte.</summary>
    public string Preview => Header.Preview;

    public bool HasPreview => ShowPreview && Header.Preview.Length > 0;

    /// <summary>Aujourd'hui : l'heure ; cette année : jour et mois ; sinon la date complète (heure locale).</summary>
    public static string ShortDate(DateTimeOffset date, DateTimeOffset now)
    {
        if (date == DateTimeOffset.MinValue)
        {
            return string.Empty;
        }

        var local = date.ToLocalTime();
        var today = now.ToLocalTime();
        var culture = CultureInfo.CurrentCulture;
        if (local.Date == today.Date)
        {
            return local.ToString("t", culture);
        }

        return local.Year == today.Year
            ? local.ToString("d MMM", culture)
            : local.ToString("d", culture);
    }
}
