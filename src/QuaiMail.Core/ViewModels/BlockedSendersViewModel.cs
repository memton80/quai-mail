using System.Collections.ObjectModel;
using CommunityToolkit.Mvvm.ComponentModel;
using QuaiMail.Core.Localization;
using QuaiMail.Core.Safety;

namespace QuaiMail.Core.ViewModels;

/// <summary>Réglages : expéditeurs bloqués (bloqués depuis un mail, débloqués ici).</summary>
public sealed partial class BlockedSendersViewModel : ObservableObject
{
    private readonly BlockedSenders _store;
    private readonly IStrings _strings;

    public BlockedSendersViewModel(BlockedSenders store, IStrings strings)
    {
        _store = store;
        _strings = strings;
        Refresh();
        _store.Changed += (_, _) => Refresh();
    }

    public ObservableCollection<TrustedSenderItem> Items { get; } = [];

    [ObservableProperty]
    public partial bool HasItems { get; set; }

    public void Remove(TrustedSenderItem item)
    {
        ArgumentNullException.ThrowIfNull(item);
        _store.Remove(item.Entry);
    }

    private void Refresh()
    {
        Items.Clear();
        foreach (var entry in _store.Domains.Concat(_store.Addresses))
        {
            Items.Add(new TrustedSenderItem(entry, entry, _strings.Format("Block_Remove", entry)));
        }

        HasItems = Items.Count > 0;
    }
}
