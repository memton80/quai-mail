using MimeKit;
using QuaiMail.Core.Invitations;

namespace QuaiMail.Core.Tests.Reading;

/// <summary>Invitations d'agenda, telles que les écrivent Google, Outlook et les autres.</summary>
public sealed class InvitationTests
{
    internal static MimeMessage Mail(string body, string method = "REQUEST", string parameters = "")
    {
        var calendar = $"BEGIN:VCALENDAR\nPRODID:-//Test//FR\nVERSION:2.0\n{(method.Length > 0 ? $"METHOD:{method}\n" : "")}{body}END:VCALENDAR\n".ReplaceLineEndings("\r\n");
        var part = new TextPart("calendar") { Text = calendar };
        if (parameters.Length > 0)
        {
            part.ContentType.Parameters.Add("method", parameters);
        }

        return new MimeMessage([new MailboxAddress("Léa", "lea@example.org")], [new MailboxAddress("Alice", "alice@example.org")], "Invitation", new MultipartAlternative { new TextPart("plain") { Text = "Invitation" }, part });
    }

    internal const string Meeting = """
        BEGIN:VEVENT
        UID:reunion-1@example.org
        SEQUENCE:2
        DTSTAMP:20261201T080000Z
        DTSTART;TZID=Europe/Paris:20261224T140000
        DTEND;TZID=Europe/Paris:20261224T153000
        SUMMARY:Point sur
          la cuisine
        LOCATION:Salle 2\, au fond
        ORGANIZER;CN=Léa Dubois:mailto:lea@example.org
        ATTENDEE;CN=Alice;PARTSTAT=NEEDS-ACTION;RSVP=TRUE:mailto:Alice@example.org
        ATTENDEE;PARTSTAT=ACCEPTED:mailto:bob@example.org
        END:VEVENT

        """;

    [Fact]
    public void An_invitation_says_what_when_where_and_who()
    {
        var invitation = Invitation.From(Mail(Meeting))!;
        Assert.Equal((InvitationKind.Request, "Point sur la cuisine", "Salle 2, au fond"), (invitation.Kind, invitation.Title, invitation.Location));
        Assert.Equal(new DateTime(2026, 12, 24, 13, 0, 0), invitation.Start!.Value.UtcDateTime);
        Assert.Equal(new DateTime(2026, 12, 24, 14, 30, 0), invitation.End!.Value.UtcDateTime);
        Assert.Equal(("Léa Dubois", "lea@example.org"), (invitation.OrganizerName, invitation.OrganizerAddress));
        Assert.Equal(["Alice@example.org", "bob@example.org"], invitation.Invited);
        Assert.False(invitation.IsAllDay || invitation.IsRecurring);
    }

    [Fact]
    public void Outlook_time_zones_all_day_and_repeated_events_are_understood()
    {
        var outlook = Invitation.From(Mail("""
            BEGIN:VTIMEZONE
            TZID:Romance Standard Time
            BEGIN:STANDARD
            DTSTART:16010101T030000
            TZOFFSETFROM:+0200
            TZOFFSETTO:+0100
            RRULE:FREQ=YEARLY;INTERVAL=1;BYDAY=-1SU;BYMONTH=10
            END:STANDARD
            BEGIN:DAYLIGHT
            DTSTART:16010101T020000
            TZOFFSETFROM:+0100
            TZOFFSETTO:+0200
            RRULE:FREQ=YEARLY;INTERVAL=1;BYDAY=-1SU;BYMONTH=3
            END:DAYLIGHT
            END:VTIMEZONE
            BEGIN:VEVENT
            UID:o1
            DTSTART;TZID=Romance Standard Time:20270701T100000
            DURATION:PT45M
            RRULE:FREQ=WEEKLY;COUNT=4
            SUMMARY:Point hebdo
            ORGANIZER:mailto:lea@example.org
            END:VEVENT

            """))!;
        Assert.Equal((new DateTime(2027, 7, 1, 8, 0, 0), new DateTime(2027, 7, 1, 8, 45, 0), true), (outlook.Start!.Value.UtcDateTime, outlook.End!.Value.UtcDateTime, outlook.IsRecurring));

        var days = Invitation.From(Mail("BEGIN:VEVENT\nUID:j\nDTSTART;VALUE=DATE:20270104\nDTEND;VALUE=DATE:20270107\nSUMMARY:Salon\nEND:VEVENT\n", method: "", parameters: "REQUEST"))!;
        Assert.True(days.IsAllDay);
        Assert.Equal((new DateTime(2027, 1, 4), new DateTime(2027, 1, 6)), (days.Start!.Value.Date, days.End!.Value.Date));

        // Fuseau inventé : l'heure écrite, telle quelle, plutôt que rien.
        var unknown = Invitation.From(Mail("BEGIN:VEVENT\nUID:x\nDTSTART;TZID=Chez moi:20270104T090000\nSUMMARY:Café\nEND:VEVENT\n"));
        Assert.Equal(9, unknown?.Start?.Hour);
    }

    [Fact]
    public void Cancellations_and_answers_are_told_apart_and_the_rest_is_left_alone()
    {
        Assert.Equal(InvitationKind.Cancel, Invitation.From(Mail(Meeting, "CANCEL"))?.Kind);
        var reply = Invitation.From(Mail("BEGIN:VEVENT\nUID:r\nDTSTART:20270104T090000Z\nSUMMARY:Café\nATTENDEE;CN=Bob;PARTSTAT=DECLINED:mailto:bob@example.org\nEND:VEVENT\n", "REPLY"))!;
        Assert.Equal((InvitationKind.Reply, "Bob", InvitationAnswer.Declined), (reply.Kind, reply.Guest, reply.GuestAnswer));

        Assert.Null(Invitation.From(Mail(Meeting, "PUBLISH")));
        Assert.Null(Invitation.From(Mail(string.Empty)));
        Assert.Null(Invitation.From(Mail("n'importe quoi\n")));
        Assert.Null(Invitation.From(new MimeMessage { Body = new TextPart("plain") { Text = Meeting } }));
    }

    [Theory]
    [InlineData(InvitationAnswer.Accepted, "ACCEPTED")]
    [InlineData(InvitationAnswer.Tentative, "TENTATIVE")]
    [InlineData(InvitationAnswer.Declined, "DECLINED")]
    public void The_answer_is_for_the_same_event_and_one_guest_only(InvitationAnswer answer, string status)
    {
        var text = Invitation.From(Mail(Meeting))!.Answer(answer, "alice@example.org", "Alice", new DateTimeOffset(2026, 12, 22, 9, 0, 0, TimeSpan.Zero));
        var lines = text.ReplaceLineEndings("\n").Replace("\n ", string.Empty, StringComparison.Ordinal).Split('\n');
        Assert.Contains("METHOD:REPLY", lines);
        Assert.Contains("UID:reunion-1@example.org", lines);
        Assert.Contains("SEQUENCE:2", lines);
        Assert.Contains("DTSTAMP:20261222T090000Z", lines);
        Assert.Contains("DTSTART:20261224T130000Z", lines);
        var guest = Assert.Single(lines, l => l.StartsWith("ATTENDEE", StringComparison.Ordinal));
        Assert.Contains($"PARTSTAT={status}", guest, StringComparison.Ordinal);
        Assert.EndsWith(":mailto:alice@example.org", guest, StringComparison.Ordinal);

        // Relue comme la réponse qu'elle est.
        var read = Invitation.From(Mail(string.Join('\n', lines.SkipWhile(l => l != "BEGIN:VEVENT").TakeWhile(l => l != "END:VCALENDAR")) + "\n", "REPLY"))!;
        Assert.Equal(("Alice", answer), (read.Guest, read.GuestAnswer));
    }
}
