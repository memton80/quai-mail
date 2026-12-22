using System.Collections.ObjectModel;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using QuaiMail.Core.Accounts;
using QuaiMail.Core.Cache;
using QuaiMail.Core.Localization;
using QuaiMail.Core.Mail;
using QuaiMail.Core.Rules;

namespace QuaiMail.Core.ViewModels;

/// <summary>Une règle dans les Réglages : ses conditions, puis ce qu'elle fait.</summary>
public sealed record RuleItem(string Id, string Title, string Details, string RemoveName);

/// <summary>Un dossier où ranger (<c>null</c> : laisser en boîte de réception).</summary>
public sealed record RuleFolder(string? Path, string Title)
{
    public override string ToString() => Title;
}

/// <summary>Réglages : règles de tri (créées ici ou par « Toujours ranger dans », retirées ici).</summary>
public sealed partial class RulesViewModel : ObservableObject
{
    private readonly RuleStore _store;
    private readonly AccountStore _accounts;
    private readonly MailCache _cache;
    private readonly IStrings _strings;

    public RulesViewModel(RuleStore store, AccountStore accounts, MailCache cache, IStrings strings)
    {
        _store = store;
        _accounts = accounts;
        _cache = cache;
        _strings = strings;
        AccountIndex = -1;
        _store.Changed += (_, _) => ShowRules();
        Refresh();
    }

    public ObservableCollection<RuleItem> Items { get; } = [];

    [ObservableProperty]
    public partial bool HasItems { get; set; }

    public ObservableCollection<Account> Accounts { get; } = [];

    [ObservableProperty]
    public partial int AccountIndex { get; set; }

    public ObservableCollection<RuleFolder> Folders { get; } = [];

    [ObservableProperty]
    public partial int FolderIndex { get; set; }

    [ObservableProperty]
    public partial string? From { get; set; }

    [ObservableProperty]
    public partial string? Subject { get; set; }

    [ObservableProperty]
    public partial bool MarkRead { get; set; }

    [ObservableProperty]
    public partial bool Flag { get; set; }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasError))]
    public partial string? ErrorMessage { get; set; }

    public bool HasError => ErrorMessage is not null;

    /// <summary>Réglages ouverts : comptes et dossiers du moment.</summary>
    public void Refresh()
    {
        Accounts.Clear();
        foreach (var account in _accounts.All)
        {
            Accounts.Add(account);
        }

        AccountIndex = -1;
        AccountIndex = Accounts.Count > 0 ? 0 : -1;
        ErrorMessage = null;
        ShowRules();
    }

    partial void OnAccountIndexChanged(int value)
    {
        Folders.Clear();
        Folders.Add(new RuleFolder(null, _strings.Get("Rules_KeepInInbox")));
        if (value >= 0 && value < Accounts.Count)
        {
            foreach (var folder in _cache.GetFolders(Accounts[value].Id).Where(f => f.CanSelect && f.Role is not (FolderRole.Inbox or FolderRole.Drafts or FolderRole.Sent)))
            {
                Folders.Add(new RuleFolder(folder.FullName, TitleOf(folder)));
            }
        }

        FolderIndex = 0;
    }

    [RelayCommand]
    public void Add()
    {
        ErrorMessage = null;
        if (AccountIndex < 0 || AccountIndex >= Accounts.Count)
        {
            return;
        }

        var rule = new MailRule
        {
            AccountId = Accounts[AccountIndex].Id,
            From = (From ?? string.Empty).Trim(),
            Subject = (Subject ?? string.Empty).Trim(),
            TargetFolder = FolderIndex > 0 && FolderIndex < Folders.Count ? Folders[FolderIndex].Path : null,
            MarkRead = MarkRead,
            Flag = Flag,
        };
        if (!_store.Add(rule))
        {
            ErrorMessage = _strings.Get(rule.IsValid ? "Rules_NotSaved" : rule.From.Length + rule.Subject.Length == 0 ? "Rules_NoCondition" : "Rules_NoAction");
            return;
        }

        (From, Subject, FolderIndex, MarkRead, Flag) = (string.Empty, string.Empty, 0, false, false);
    }

    public void Remove(RuleItem item)
    {
        ArgumentNullException.ThrowIfNull(item);
        _store.Remove(item.Id);
    }

    private string TitleOf(MailFolderInfo folder) =>
        folder.Depth > 0 ? folder.FullName : folder.Role == FolderRole.None ? folder.Name : _strings.Get("Folder_" + folder.Role);

    private void ShowRules()
    {
        Items.Clear();
        foreach (var rule in _store.All)
        {
            var conditions = new List<string>();
            if (rule.From.Length > 0)
            {
                conditions.Add(_strings.Format("Rules_IfFrom", rule.From));
            }

            if (rule.Subject.Length > 0)
            {
                conditions.Add(_strings.Format("Rules_IfSubject", rule.Subject));
            }

            var actions = new List<string>();
            if (rule.TargetFolder is { } target)
            {
                var folder = _cache.GetFolders(rule.AccountId).FirstOrDefault(f => f.FullName == target);
                actions.Add(_strings.Format("Rules_ThenMove", folder is null ? target : TitleOf(folder)));
            }

            if (rule.MarkRead)
            {
                actions.Add(_strings.Get("Rules_ThenRead"));
            }

            if (rule.Flag)
            {
                actions.Add(_strings.Get("Rules_ThenFlag"));
            }

            var title = string.Join(", ", conditions);
            Items.Add(new RuleItem(rule.Id, title, $"{_accounts.Find(rule.AccountId)?.Title} : {string.Join(", ", actions)}", _strings.Format("Rules_Remove", title)));
        }

        HasItems = Items.Count > 0;
    }
}
