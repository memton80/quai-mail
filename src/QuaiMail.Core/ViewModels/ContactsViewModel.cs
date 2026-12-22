using System.Collections.ObjectModel;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using QuaiMail.Core.Contacts;
using QuaiMail.Core.Localization;

namespace QuaiMail.Core.ViewModels;

/// <summary>Une ligne du carnet d'adresses.</summary>
public sealed record ContactItem(string Address, string Title, string Details, string RemoveName);

/// <summary>Carnet d'adresses dans les Réglages : voir, ajouter, renommer (en ajoutant la même adresse), retirer.</summary>
public sealed partial class ContactsViewModel : ObservableObject
{
    private readonly ContactBook _book;
    private readonly IStrings _strings;

    public ContactsViewModel(ContactBook book, IStrings strings)
    {
        _book = book;
        _strings = strings;
        Refresh();
        _book.Changed += (_, _) => Refresh();
    }

    public ObservableCollection<ContactItem> Items { get; } = [];

    [ObservableProperty]
    public partial bool HasItems { get; set; }

    /// <summary>« Léa Dubois &lt;lea@example.org&gt; », ou l'adresse seule.</summary>
    [ObservableProperty]
    public partial string? NewEntry { get; set; }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasError))]
    public partial string? ErrorMessage { get; set; }

    public bool HasError => ErrorMessage is not null;

    partial void OnNewEntryChanged(string? value) => ErrorMessage = null;

    [RelayCommand]
    public void Add()
    {
        var parsed = Compose.Recipients.Parse(NewEntry, out var invalid);
        if (parsed.Count == 0 || invalid.Count > 0)
        {
            ErrorMessage = _strings.Format("Contacts_Invalid", (NewEntry ?? string.Empty).Trim());
            return;
        }

        foreach (var contact in parsed)
        {
            _book.Add(contact.Name, contact.Address);
        }

        NewEntry = string.Empty;
    }

    public void Remove(ContactItem item)
    {
        ArgumentNullException.ThrowIfNull(item);
        _book.Remove(item.Address);
    }

    private void Refresh()
    {
        Items.Clear();
        foreach (var contact in _book.All)
        {
            var title = contact.Name.Length > 0 ? contact.Name : contact.Address;
            Items.Add(new ContactItem(contact.Address, title, contact.Name.Length > 0 ? contact.Address : string.Empty, _strings.Format("Contacts_Remove", title)));
        }

        HasItems = Items.Count > 0;
    }
}
