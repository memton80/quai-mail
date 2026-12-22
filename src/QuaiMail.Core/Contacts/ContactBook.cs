using System.Globalization;
using System.Text;
using System.Text.Json;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using MimeKit;
using QuaiMail.Core.Safety;
using QuaiMail.Core.Storage;

namespace QuaiMail.Core.Contacts;

/// <summary>Une personne du carnet d'adresses.</summary>
public sealed record Contact
{
    /// <summary>Adresse, en minuscules (identifie le contact).</summary>
    public required string Address { get; init; }

    public string Name { get; init; } = string.Empty;

    /// <summary>Messages envoyés à cette adresse : les plus fréquentes sont proposées d'abord.</summary>
    public int Uses { get; init; }

    public DateTimeOffset LastUsed { get; init; }
}

/// <summary>Contenu de <c>contacts.json</c>.</summary>
public sealed class ContactList
{
    public List<Contact> Contacts { get; set; } = [];
}

/// <summary>
/// Carnet d'adresses (<c>%LOCALAPPDATA%\QuaiMail\contacts.json</c>), sur cet ordinateur seulement : les adresses à qui l'on
/// écrit (réglage), et celles ajoutées à la main ou depuis un mail. Rien n'est journalisé de son contenu.
/// </summary>
public sealed class ContactBook
{
    private readonly string _path;
    private readonly TimeProvider _time;
    private readonly ILogger _logger;
    private readonly Lock _gate = new();
    private List<Contact>? _contacts;

    public ContactBook(AppPaths paths, TimeProvider? time = null, ILogger<ContactBook>? logger = null)
        : this(paths.ContactsFile, time, logger)
    {
    }

    public ContactBook(string path, TimeProvider? time = null, ILogger<ContactBook>? logger = null)
    {
        _path = path;
        _time = time ?? TimeProvider.System;
        _logger = logger ?? NullLogger<ContactBook>.Instance;
    }

    /// <summary>Déclenché après chaque changement enregistré.</summary>
    public event EventHandler? Changed;

    /// <summary>Contacts par nom, puis par adresse.</summary>
    public IReadOnlyList<Contact> All
    {
        get
        {
            lock (_gate)
            {
                return [.. Load().OrderBy(c => c.Name.Length == 0 ? c.Address : c.Name, StringComparer.CurrentCultureIgnoreCase)];
            }
        }
    }

    /// <summary>Ajoute un contact, ou change son nom.</summary>
    /// <returns><c>false</c> si l'adresse est invalide, ou si rien ne change.</returns>
    public bool Add(string? name, string? address)
    {
        if (TrustedSenders.NormalizeAddress(address) is not { } normalized)
        {
            return false;
        }

        var clean = Clean(name, normalized);
        return Change(contacts =>
        {
            var at = contacts.FindIndex(c => c.Address == normalized);
            if (at < 0)
            {
                contacts.Add(new Contact { Address = normalized, Name = clean });
                return true;
            }

            if (clean.Length == 0 || contacts[at].Name == clean)
            {
                return false;
            }

            contacts[at] = contacts[at] with { Name = clean };
            return true;
        });
    }

    /// <summary>Un message leur est envoyé : retenus, et proposés plus haut la prochaine fois. Un nom choisi n'est pas changé.</summary>
    public void Remember(IEnumerable<MailboxAddress> recipients)
    {
        var used = recipients.Select(r => (Address: TrustedSenders.NormalizeAddress(r.Address), r.Name)).Where(r => r.Address is not null).DistinctBy(r => r.Address).ToList();
        if (used.Count == 0)
        {
            return;
        }

        var now = _time.GetUtcNow();
        Change(contacts =>
        {
            foreach (var (address, name) in used)
            {
                var at = contacts.FindIndex(c => c.Address == address);
                var contact = at < 0 ? new Contact { Address = address! } : contacts[at];
                contact = contact with { Name = contact.Name.Length > 0 ? contact.Name : Clean(name, address!), Uses = contact.Uses + 1, LastUsed = now };
                if (at < 0)
                {
                    contacts.Add(contact);
                }
                else
                {
                    contacts[at] = contact;
                }
            }

            return true;
        });
    }

    /// <summary>Contacts d'une sauvegarde : ceux qui manquent sont ajoutés, les autres gardent leur nom.</summary>
    public void Import(IEnumerable<Contact> contacts)
    {
        ArgumentNullException.ThrowIfNull(contacts);
        Change(book =>
        {
            var changed = false;
            foreach (var contact in contacts.Where(c => c is not null))
            {
                if (TrustedSenders.NormalizeAddress(contact.Address) is { } address && book.All(c => c.Address != address))
                {
                    book.Add(contact with { Address = address, Name = Clean(contact.Name, address), Uses = Math.Max(0, contact.Uses) });
                    changed = true;
                }
            }

            return changed;
        });
    }

    public bool Remove(string address) => Change(contacts => contacts.RemoveAll(c => c.Address == address) > 0);

    /// <summary>
    /// Contacts dont un mot du nom, l'adresse ou son domaine commence par ce qui est tapé (sans accents ni majuscules) ; les
    /// plus utilisés d'abord.
    /// </summary>
    public IReadOnlyList<Contact> Find(string text, int limit)
    {
        var words = Fold(text).Split(' ', StringSplitOptions.RemoveEmptyEntries);
        if (words.Length == 0)
        {
            return [];
        }

        lock (_gate)
        {
            return [.. Load()
                .Where(c =>
                {
                    var parts = Fold(c.Name).Split([' ', '-', '\''], StringSplitOptions.RemoveEmptyEntries)
                        .Concat(c.Address.Split(['@', '.', '-', '_'], StringSplitOptions.RemoveEmptyEntries))
                        .Append(c.Address)
                        .ToList();
                    return words.All(w => parts.Any(p => p.StartsWith(w, StringComparison.Ordinal)));
                })
                .OrderByDescending(c => c.Uses)
                .ThenByDescending(c => c.LastUsed)
                .ThenBy(c => c.Address, StringComparer.Ordinal)
                .Take(limit)];
        }
    }

    /// <summary>Texte comparable : minuscules, sans accents.</summary>
    internal static string Fold(string? text)
    {
        var folded = new StringBuilder();
        foreach (var c in (text ?? string.Empty).Normalize(NormalizationForm.FormD))
        {
            if (CharUnicodeInfo.GetUnicodeCategory(c) != UnicodeCategory.NonSpacingMark)
            {
                folded.Append(char.ToLowerInvariant(c));
            }
        }

        return folded.ToString().Normalize(NormalizationForm.FormC);
    }

    /// <summary>Nom sur une ligne ; vide s'il ne fait que répéter l'adresse.</summary>
    private static string Clean(string? name, string address)
    {
        var clean = string.Join(' ', (name ?? string.Empty).Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries)).Trim('"', '\'', ' ');
        return string.Equals(clean, address, StringComparison.OrdinalIgnoreCase) ? string.Empty : clean;
    }

    private bool Change(Func<List<Contact>, bool> change)
    {
        lock (_gate)
        {
            var updated = Load().ToList();
            if (!change(updated))
            {
                return false;
            }

            try
            {
                JsonFile.Write(_path, new ContactList { Contacts = updated }, QuaiMailJsonContext.Default.ContactList);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                // Un confort : un message ne doit jamais échouer parce que le carnet n'a pas pu être écrit.
                _logger.LogWarning("Carnet d'adresses non enregistré ({Error})", ex.GetType().Name);
                return false;
            }

            _contacts = updated;
        }

        Changed?.Invoke(this, EventArgs.Empty);
        return true;
    }

    private List<Contact> Load()
    {
        if (_contacts is not null)
        {
            return _contacts;
        }

        try
        {
            _contacts = [.. (JsonFile.Read(_path, QuaiMailJsonContext.Default.ContactList)?.Contacts ?? [])
                .Where(c => c is not null && TrustedSenders.NormalizeAddress(c.Address) == c.Address)
                .DistinctBy(c => c.Address)
                .Select(c => c.Name is null ? c with { Name = string.Empty } : c)];
        }
        catch (Exception ex) when (ex is JsonException or NotSupportedException or IOException or UnauthorizedAccessException)
        {
            _logger.LogWarning("Carnet d'adresses illisible ({Error}), mis de côté", ex.GetType().Name);
            try
            {
                JsonFile.Quarantine(_path);
            }
            catch (Exception quarantine) when (quarantine is IOException or UnauthorizedAccessException)
            {
                // Le fichier reste en place ; il sera remplacé au prochain enregistrement.
            }

            _contacts = [];
        }

        return _contacts;
    }
}
