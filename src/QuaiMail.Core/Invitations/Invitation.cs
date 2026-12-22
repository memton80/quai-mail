using Ical.Net.CalendarComponents;
using Ical.Net.DataTypes;
using Ical.Net.Serialization;
using MimeKit;
using IcsCalendar = Ical.Net.Calendar;

namespace QuaiMail.Core.Invitations;

public enum InvitationKind
{
    /// <summary>Invitation, ou sa mise à jour : une réponse est attendue.</summary>
    Request,

    /// <summary>Évènement annulé par son organisateur.</summary>
    Cancel,

    /// <summary>Réponse d'un invité.</summary>
    Reply,
}

public enum InvitationAnswer
{
    Accepted,
    Tentative,
    Declined,
}

/// <summary>
/// Invitation d'agenda contenue dans un mail (iCalendar et iTIP, RFC 5545 et 5546). Lue sans rien changer nulle part ; une
/// réponse n'est que préparée, jamais envoyée d'ici.
/// </summary>
public sealed class Invitation
{
    private const int MaxLength = 512 * 1024;

    private readonly CalendarEvent _event;

    private Invitation(InvitationKind kind, CalendarEvent item)
    {
        _event = item;
        Kind = kind;
        Title = OneLine(item.Summary);
        Location = OneLine(item.Location);
        IsAllDay = item.DtStart is { HasTime: false };
        IsRecurring = item.RecurrenceRule is not null;
        Start = ToLocal(item.DtStart);
        End = ToLocal(item.DtEnd ?? (item.DtStart is { } start && item.Duration is { } duration ? start.Add(duration) : null));
        if (IsAllDay && End is { } next && next > Start)
        {
            // Le dernier jour écrit est le lendemain de la fin.
            End = next.AddDays(-1);
        }

        OrganizerName = OneLine(item.Organizer?.CommonName);
        OrganizerAddress = Address(item.Organizer?.Value);
        Invited = [.. item.Attendees.Select(a => Address(a.Value)).Where(a => a.Length > 0)];
        if (kind == InvitationKind.Reply && item.Attendees.FirstOrDefault() is { } guest)
        {
            Guest = OneLine(guest.CommonName) is { Length: > 0 } name ? name : Address(guest.Value);
            GuestAnswer = guest.ParticipationStatus?.ToUpperInvariant() switch
            {
                "ACCEPTED" => InvitationAnswer.Accepted,
                "TENTATIVE" => InvitationAnswer.Tentative,
                "DECLINED" => InvitationAnswer.Declined,
                _ => null,
            };
        }
    }

    public InvitationKind Kind { get; }

    public string Title { get; }

    /// <summary>Début, à l'heure de cet ordinateur.</summary>
    public DateTimeOffset? Start { get; }

    /// <summary>Fin, à l'heure de cet ordinateur ; dernier jour compris pour un évènement de journées entières.</summary>
    public DateTimeOffset? End { get; }

    public bool IsAllDay { get; }

    public bool IsRecurring { get; }

    public string Location { get; }

    public string OrganizerName { get; }

    public string OrganizerAddress { get; }

    /// <summary>Adresses des invités.</summary>
    public IReadOnlyList<string> Invited { get; }

    /// <summary>Réponse reçue : qui, et ce qu'il a répondu.</summary>
    public string? Guest { get; }

    public InvitationAnswer? GuestAnswer { get; }

    /// <summary>L'invitation d'un mail, <c>null</c> s'il n'en contient pas (ou si elle est illisible : le mail se lit quand même).</summary>
    public static Invitation? From(MimeMessage message)
    {
        ArgumentNullException.ThrowIfNull(message);
        var part = message.BodyParts.OfType<TextPart>().FirstOrDefault(p => p.ContentType.IsMimeType("text", "calendar"));
        if (part is null)
        {
            return null;
        }

        try
        {
            var text = part.Text;
            if (text.Length > MaxLength || IcsCalendar.Load(text) is not { } calendar || calendar.Events.FirstOrDefault() is not { } item)
            {
                return null;
            }

            return (calendar.Method ?? part.ContentType.Parameters["method"])?.ToUpperInvariant() switch
            {
                "REQUEST" => new Invitation(InvitationKind.Request, item),
                "CANCEL" => new Invitation(InvitationKind.Cancel, item),
                "REPLY" => new Invitation(InvitationKind.Reply, item),
                _ => null,
            };
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            // Calendrier abîmé (la bibliothèque a plusieurs façons de le dire) : il reste une simple pièce jointe.
            return null;
        }
    }

    /// <summary>Réponse à joindre au mail pour l'organisateur : son agenda la comprend.</summary>
    public string Answer(InvitationAnswer answer, string address, string name, DateTimeOffset now)
    {
        var reply = new CalendarEvent
        {
            Uid = _event.Uid,
            Sequence = _event.Sequence,
            DtStamp = new CalDateTime(now.UtcDateTime, CalDateTime.UtcTzId),
            DtStart = InUtc(_event.DtStart),
            DtEnd = InUtc(_event.DtEnd),
            Summary = _event.Summary,
            Organizer = _event.Organizer,
        };
        if (_event.DtEnd is null && _event.Duration is { } duration)
        {
            reply.Duration = duration;
        }

        if (_event.RecurrenceIdentifier is { } occurrence)
        {
            // Une seule date d'un évènement qui se répète.
            reply.RecurrenceIdentifier = new RecurrenceIdentifier(InUtc(occurrence.StartTime)!, occurrence.Range);
        }

        var guest = new Attendee(new Uri("mailto:" + address))
        {
            ParticipationStatus = answer switch { InvitationAnswer.Accepted => "ACCEPTED", InvitationAnswer.Tentative => "TENTATIVE", _ => "DECLINED" },
        };
        if (!string.IsNullOrWhiteSpace(name))
        {
            guest.CommonName = OneLine(name);
        }

        reply.Attendees.Add(guest);
        var calendar = new IcsCalendar { Method = "REPLY", ProductId = "-//Quai Mail//FR" };
        calendar.Events.Add(reply);
        return new CalendarSerializer(calendar).SerializeToString() ?? throw new InvalidOperationException("Réponse à l'invitation vide.");
    }

    /// <summary>Heure universelle : la réponse n'a pas à redécrire le fuseau de l'invitation.</summary>
    private static CalDateTime? InUtc(CalDateTime? time) =>
        time is null || !time.HasTime || time.IsFloating || time.IsUtc ? time : new CalDateTime(time.AsUtc, CalDateTime.UtcTzId);

    private static DateTimeOffset? ToLocal(CalDateTime? time)
    {
        if (time is null)
        {
            return null;
        }

        if (time.HasTime && !time.IsFloating)
        {
            try
            {
                return new DateTimeOffset(time.AsUtc, TimeSpan.Zero).ToLocalTime();
            }
            catch (Exception ex) when (ex is not OutOfMemoryException)
            {
                // Fuseau inconnu, inventé par le logiciel d'envoi : l'heure écrite, telle quelle.
            }
        }

        return new DateTimeOffset(DateTime.SpecifyKind(time.Value, DateTimeKind.Unspecified));
    }

    private static string Address(Uri? value) =>
        value is { Scheme: "mailto" } ? Uri.UnescapeDataString(value.OriginalString["mailto:".Length..]).Trim() : string.Empty;

    private static string OneLine(string? text) => string.Join(' ', (text ?? string.Empty).Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries));
}
