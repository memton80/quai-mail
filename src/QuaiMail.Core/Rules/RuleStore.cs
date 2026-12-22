using System.Text.Json;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using QuaiMail.Core.Mail;
using QuaiMail.Core.Storage;

namespace QuaiMail.Core.Rules;

/// <summary>Règles de tri (<c>%LOCALAPPDATA%\QuaiMail\rules.json</c>), sur cet ordinateur seulement. La première qui convient s'applique.</summary>
public sealed class RuleStore
{
    private readonly string _path;
    private readonly ILogger _logger;
    private readonly Lock _gate = new();
    private MailRuleList? _list;

    public RuleStore(AppPaths paths, ILogger<RuleStore>? logger = null)
    {
        _path = paths.RulesFile;
        _logger = logger ?? NullLogger<RuleStore>.Instance;
    }

    /// <summary>Déclenché après chaque ajout ou retrait de règle.</summary>
    public event EventHandler? Changed;

    public IReadOnlyList<MailRule> All
    {
        get
        {
            lock (_gate)
            {
                return [.. Load().Rules];
            }
        }
    }

    public bool HasFor(string accountId) => All.Any(r => r.AccountId == accountId);

    public MailRule? Match(string accountId, MessageHeader header) => All.FirstOrDefault(r => r.AccountId == accountId && r.Matches(header));

    /// <summary>Ajoute une règle ; celle du même compte qui a les mêmes conditions est remplacée.</summary>
    /// <returns><c>false</c> si la règle est incomplète ou n'a pas pu être enregistrée.</returns>
    public bool Add(MailRule rule)
    {
        ArgumentNullException.ThrowIfNull(rule);
        static string Key(MailRule r) => $"{r.AccountId}\n{r.From.Trim()}\n{r.Subject.Trim()}";
        return rule.IsValid && Change(list =>
        {
            var at = list.Rules.FindIndex(r => string.Equals(Key(r), Key(rule), StringComparison.OrdinalIgnoreCase));
            if (at < 0)
            {
                list.Rules.Add(rule);
            }
            else
            {
                list.Rules[at] = rule with { Id = list.Rules[at].Id };
            }

            return true;
        });
    }

    public bool Remove(string id) => Change(list => list.Rules.RemoveAll(r => r.Id == id) > 0);

    /// <summary>Dossier renommé dans Quai Mail : les règles qui y rangent le suivent.</summary>
    public void RenameFolder(string accountId, string from, string to) =>
        Change(list =>
        {
            var changed = false;
            for (var i = 0; i < list.Rules.Count; i++)
            {
                if (list.Rules[i].AccountId == accountId && list.Rules[i].TargetFolder == from)
                {
                    list.Rules[i] = list.Rules[i] with { TargetFolder = to };
                    changed = true;
                }
            }

            return changed;
        });

    /// <summary>Dossier supprimé : les règles qui y rangeaient n'ont plus de sens.</summary>
    public void RemoveFolder(string accountId, string folder) => Change(list => list.Rules.RemoveAll(r => r.AccountId == accountId && r.TargetFolder == folder) > 0);

    public void RemoveAccount(string accountId) => Change(list => list.Marks.Remove(accountId) | list.Rules.RemoveAll(r => r.AccountId == accountId) > 0);

    public InboxMark? MarkOf(string accountId)
    {
        lock (_gate)
        {
            return Load().Marks.GetValueOrDefault(accountId);
        }
    }

    /// <summary>Note jusqu'où la boîte de réception a été vue (<c>null</c> : oublié, plus rien à ranger).</summary>
    public void SetMark(string accountId, InboxMark? mark)
    {
        if (MarkOf(accountId) != mark)
        {
            Change(
                list =>
                {
                    if (mark is null)
                    {
                        return list.Marks.Remove(accountId);
                    }

                    list.Marks[accountId] = mark;
                    return true;
                },
                notify: false);
        }
    }

    private bool Change(Func<MailRuleList, bool> change, bool notify = true)
    {
        lock (_gate)
        {
            var current = Load();
            var updated = new MailRuleList { Rules = [.. current.Rules], Marks = new Dictionary<string, InboxMark>(current.Marks) };
            if (!change(updated))
            {
                return false;
            }

            try
            {
                JsonFile.Write(_path, updated, QuaiMailJsonContext.Default.MailRuleList);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                _logger.LogWarning("Règles de tri non enregistrées ({Error})", ex.GetType().Name);
                return false;
            }

            _list = updated;
        }

        if (notify)
        {
            Changed?.Invoke(this, EventArgs.Empty);
        }

        return true;
    }

    private MailRuleList Load()
    {
        if (_list is not null)
        {
            return _list;
        }

        try
        {
            var read = JsonFile.Read(_path, QuaiMailJsonContext.Default.MailRuleList) ?? new MailRuleList();
            _list = new MailRuleList { Rules = [.. (read.Rules ?? []).Where(r => r is { AccountId: not null, IsValid: true })], Marks = read.Marks ?? [] };
        }
        catch (Exception ex) when (ex is JsonException or NotSupportedException or IOException or UnauthorizedAccessException)
        {
            _logger.LogWarning("Règles de tri illisibles ({Error}), mises de côté", ex.GetType().Name);
            try
            {
                JsonFile.Quarantine(_path);
            }
            catch (Exception quarantine) when (quarantine is IOException or UnauthorizedAccessException)
            {
                // Le fichier reste en place ; il sera remplacé au prochain enregistrement.
            }

            _list = new MailRuleList();
        }

        return _list;
    }
}
