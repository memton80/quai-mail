using System.Collections.ObjectModel;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using QuaiMail.Core.Localization;
using QuaiMail.Core.Safety;

namespace QuaiMail.Core.ViewModels;

/// <summary>Une ligne de la liste des expéditeurs sûrs (adresse, ou domaine entier).</summary>
/// <param name="Entry">Valeur enregistrée (adresse ou domaine).</param>
/// <param name="Label">Texte affiché.</param>
/// <param name="RemoveName">Nom d'accessibilité du bouton « Retirer ».</param>
public sealed record TrustedSenderItem(string Entry, string Label, string RemoveName);

/// <summary>Réglages : expéditeurs sûrs (ajoutés depuis la lecture d'un mail ou ici, retirés ici).</summary>
public sealed partial class TrustedSendersViewModel : ObservableObject
{
    private readonly TrustedSenders _store;
    private readonly IStrings _strings;

    public TrustedSendersViewModel(TrustedSenders store, IStrings strings)
    {
        _store = store;
        _strings = strings;
        Refresh();
        _store.Changed += (_, _) => Refresh();
    }

    public ObservableCollection<TrustedSenderItem> Items { get; } = [];

    [ObservableProperty]
    public partial bool HasItems { get; set; }

    /// <summary>Adresse ou domaine saisi, à ajouter.</summary>
    [ObservableProperty]
    public partial string? NewEntry { get; set; }

    /// <summary>Pourquoi la dernière saisie n'a pas été ajoutée.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasError))]
    public partial string? ErrorMessage { get; set; }

    public bool HasError => ErrorMessage is not null;

    partial void OnNewEntryChanged(string? value) => ErrorMessage = null;

    /// <summary>
    /// « Ajouter » : une adresse (« lea@example.org », ou « Léa &lt;lea@example.org&gt; » collé tel quel) ou un domaine
    /// entier (« example.org », « @example.org »), sauf celui d'une messagerie ouverte à tous.
    /// </summary>
    [RelayCommand]
    public void Add()
    {
        var text = (NewEntry ?? string.Empty).Trim();
        if (text.LastIndexOf('@') > 0)
        {
            var address = MimeKit.MailboxAddress.TryParse(text, out var parsed) ? parsed.Address : text;
            if (TrustedSenders.NormalizeAddress(address) is not { } normalized)
            {
                ErrorMessage = _strings.Format("Trusted_Invalid", text);
                return;
            }

            if (!_store.TrustAddress(normalized))
            {
                ErrorMessage = _strings.Format("Trusted_Already", normalized);
                return;
            }
        }
        else
        {
            var domain = text.TrimStart('@');
            if (!Accounts.MailAddressRules.IsValidHost(domain) || !domain.Contains('.', StringComparison.Ordinal))
            {
                ErrorMessage = _strings.Format("Trusted_Invalid", text);
                return;
            }

            if (!TrustedSenders.CanTrustDomain(domain))
            {
                ErrorMessage = _strings.Format("Trusted_PublicDomain", domain);
                return;
            }

            if (!_store.TrustDomain(domain))
            {
                ErrorMessage = _strings.Format("Trusted_Already", domain);
                return;
            }
        }

        NewEntry = string.Empty;
    }

    public void Remove(TrustedSenderItem item)
    {
        ArgumentNullException.ThrowIfNull(item);
        _store.Remove(item.Entry);
    }

    private void Refresh()
    {
        Items.Clear();
        foreach (var domain in _store.Domains)
        {
            var label = _strings.Format("Trusted_DomainEntry", domain);
            Items.Add(new TrustedSenderItem(domain, label, _strings.Format("Trusted_Remove", label)));
        }

        foreach (var address in _store.Addresses)
        {
            Items.Add(new TrustedSenderItem(address, address, _strings.Format("Trusted_Remove", address)));
        }

        HasItems = Items.Count > 0;
    }
}
