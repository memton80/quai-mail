using System.Collections.ObjectModel;

namespace QuaiMail.Core.ViewModels;

/// <summary>
/// Liste des mails groupée par conversation : une ligne par conversation (le premier mail dans l'ordre de la liste, donc le
/// plus récent), les autres en dessous quand elle est dépliée. Les conversations viennent des mails eux-mêmes (Message-Id et
/// références), jamais de l'objet : deux « Bonjour » ne sont pas mêlés. La liste complète, elle, ne change pas.
/// </summary>
public sealed class ConversationList
{
    private readonly ObservableCollection<MessageItemViewModel> _source;
    private readonly HashSet<(string, string, uint)> _expanded = [];
    private Dictionary<MessageItemViewModel, List<MessageItemViewModel>> _conversations = [];
    private int _deferred;
    private bool _dirty;

    public ConversationList(ObservableCollection<MessageItemViewModel> source)
    {
        ArgumentNullException.ThrowIfNull(source);
        _source = source;
        _source.CollectionChanged += (_, _) => OnSourceChanged();
    }

    /// <summary>Lignes à afficher (vide quand le groupement est coupé : la liste complète sert alors directement).</summary>
    public ObservableCollection<MessageItemViewModel> Rows { get; } = [];

    public bool IsActive
    {
        get;
        set
        {
            if (field == value)
            {
                return;
            }

            field = value;
            if (value)
            {
                Rebuild();
                return;
            }

            Rows.Clear();
            _conversations = [];
            foreach (var row in _source)
            {
                (row.ConversationCount, row.IsConversationExpanded, row.IsInConversation, row.ConversationHasUnread) = (0, false, false, false);
            }
        }
    }

    /// <summary>Plusieurs changements d'affilée : une seule mise à jour, à la fin.</summary>
    public IDisposable Defer()
    {
        _deferred++;
        return new Deferral(this);
    }

    /// <summary>Mails visés par une action sur cette ligne : toute la conversation si elle est repliée, sinon ce seul mail.</summary>
    public IReadOnlyList<MessageItemViewModel> MembersOf(MessageItemViewModel row)
    {
        ArgumentNullException.ThrowIfNull(row);
        return IsActive && row is { ConversationCount: > 1, IsConversationExpanded: false } && _conversations.TryGetValue(row, out var members) ? members : [row];
    }

    /// <summary>Déplie ou replie la conversation de cette ligne.</summary>
    public void Toggle(MessageItemViewModel row)
    {
        ArgumentNullException.ThrowIfNull(row);
        if (!_conversations.TryGetValue(row, out var members) || members.Count < 2)
        {
            return;
        }

        if (members[0].IsConversationExpanded)
        {
            _expanded.ExceptWith(members.Select(m => m.Key));
        }
        else
        {
            _expanded.UnionWith(members.Select(m => m.Key));
        }

        Rebuild();
    }

    /// <summary>Un mail ouvert par une notification doit se voir : sa conversation se déplie s'il y est caché.</summary>
    public void Reveal(MessageItemViewModel row)
    {
        if (IsActive && _conversations.TryGetValue(row, out var members) && members.Count > 1 && !ReferenceEquals(members[0], row) && !members[0].IsConversationExpanded)
        {
            _expanded.UnionWith(members.Select(m => m.Key));
            Rebuild();
        }
    }

    /// <summary>Lu / non lu changé : une conversation repliée dit si elle cache un mail non lu.</summary>
    public void UpdateUnread()
    {
        foreach (var members in _conversations.Values)
        {
            members[0].ConversationHasUnread = members.Skip(1).Any(m => !m.IsRead);
        }
    }

    private void OnSourceChanged()
    {
        if (!IsActive)
        {
            return;
        }

        if (_deferred > 0)
        {
            _dirty = true;
        }
        else
        {
            Rebuild();
        }
    }

    private void Resume()
    {
        if (--_deferred == 0 && _dirty)
        {
            _dirty = false;
            Rebuild();
        }
    }

    private void Rebuild()
    {
        var conversations = Group(_source);
        _conversations = conversations.SelectMany(members => members.Select(m => (m, members))).ToDictionary(p => p.m, p => p.members);
        var wanted = new List<MessageItemViewModel>();
        foreach (var members in conversations)
        {
            var expanded = members.Count > 1 && members.Any(m => _expanded.Contains(m.Key));
            for (var i = 0; i < members.Count; i++)
            {
                members[i].ConversationCount = i == 0 && members.Count > 1 ? members.Count : 0;
                members[i].IsConversationExpanded = i == 0 && expanded;
                members[i].IsInConversation = i > 0;
            }

            wanted.AddRange(expanded ? members : [members[0]]);
        }

        UpdateUnread();
        Show(wanted);
    }

    /// <summary>Change le moins de lignes possible : la sélection et le défilement restent.</summary>
    private void Show(List<MessageItemViewModel> wanted)
    {
        var keep = wanted.ToHashSet();
        for (var i = Rows.Count - 1; i >= 0; i--)
        {
            if (!keep.Contains(Rows[i]))
            {
                Rows.RemoveAt(i);
            }
        }

        for (var i = 0; i < wanted.Count; i++)
        {
            if (i < Rows.Count && ReferenceEquals(Rows[i], wanted[i]))
            {
                continue;
            }

            var at = Rows.IndexOf(wanted[i]);
            if (at >= 0)
            {
                Rows.Move(at, i);
            }
            else
            {
                Rows.Insert(i, wanted[i]);
            }
        }
    }

    /// <summary>
    /// Conversations d'une liste, dans l'ordre de leur premier mail : deux mails d'un même compte sont ensemble dès que l'un cite
    /// l'autre, ou qu'ils citent le même mail (absent de la liste ou non).
    /// </summary>
    internal static List<List<MessageItemViewModel>> Group(IReadOnlyList<MessageItemViewModel> rows)
    {
        var parent = Enumerable.Range(0, rows.Count).ToArray();
        int Root(int i)
        {
            while (parent[i] != i)
            {
                parent[i] = parent[parent[i]];
                i = parent[i];
            }

            return i;
        }

        var owners = new Dictionary<(string, string), int>();
        for (var i = 0; i < rows.Count; i++)
        {
            foreach (var id in rows[i].Header.Thread.Split(' ', StringSplitOptions.RemoveEmptyEntries).Append(rows[i].Header.MessageId))
            {
                if (id.Length == 0 || owners.TryAdd((rows[i].AccountId, id), i))
                {
                    continue;
                }

                var (a, b) = (Root(i), Root(owners[(rows[i].AccountId, id)]));
                parent[Math.Max(a, b)] = Math.Min(a, b);
            }
        }

        return [.. rows.Select((row, i) => (Row: row, Root: Root(i))).GroupBy(p => p.Root).Select(g => g.Select(p => p.Row).ToList())];
    }

    private sealed class Deferral(ConversationList list) : IDisposable
    {
        private ConversationList? _list = list;

        public void Dispose()
        {
            _list?.Resume();
            _list = null;
        }
    }
}
