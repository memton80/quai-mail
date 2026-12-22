using MimeKit;
using QuaiMail.Core.Accounts;
using QuaiMail.Core.Drafts;
using QuaiMail.Core.Invitations;
using QuaiMail.Core.Tests.Reading;
using QuaiMail.Core.Tests.Support;
using QuaiMail.Core.ViewModels;

namespace QuaiMail.Core.Tests.ViewModels;

/// <summary>Répondre à une invitation : un message prêt, envoyé par l'utilisateur.</summary>
public sealed partial class MailViewModelsTests
{
    [Fact]
    public async Task Accepting_prepares_the_answer_and_only_the_user_sends_it()
    {
        var reader = await ShowAsync(InvitationTests.Mail(InvitationTests.Meeting));
        Assert.True(reader is { HasInvitation: true, CanAnswerInvitation: true });
        Assert.Equal("Invitation_RequestTitle(Point sur la cuisine)", reader.InvitationTitle);
        Assert.Contains("Invitation_Where(Salle 2, au fond)", reader.InvitationMessage, StringComparison.Ordinal);
        Assert.Contains("Invitation_Who(Léa Dubois <lea@example.org>)", reader.InvitationMessage, StringComparison.Ordinal);
        Assert.StartsWith("Invitation_Hours(", reader.InvitationMessage, StringComparison.Ordinal);

        var account = reader.Account! with { DisplayName = "Alice" };
        _accounts.Save(account);
        var composer = new ComposerViewModel(_accounts, new DraftStore(_paths), _mail, _shell, _dialogs, Files, new KeyStrings());
        reader.AnswerInvitation = answer => composer.AnswerInvitationAsync(reader.Content!, account, answer, reader.Folder);
        await reader.AcceptInvitationCommand.ExecuteAsync(null);

        Assert.True(composer is { IsOpen: true, HasCalendar: true });
        Assert.Equal(("Léa Dubois <lea@example.org>", "Invitation_SubjectAccepted(Point sur la cuisine)"), (composer.To, composer.Subject));
        Assert.Empty(_mail.Sent);

        await composer.SendAsync();
        var sent = Assert.Single(_mail.Sent);
        var calendar = Assert.Single(sent.BodyParts.OfType<TextPart>(), p => p.ContentType.IsMimeType("text", "calendar"));
        Assert.Equal("REPLY", calendar.ContentType.Parameters["method"]);
        Assert.Equal((InvitationAnswer.Accepted, "Alice"), (Invitation.From(sent)!.GuestAnswer, Invitation.From(sent)!.Guest));
        Assert.IsType<MultipartAlternative>(sent.Body);
        Assert.StartsWith("Invitation_BodyAccepted", sent.TextBody, StringComparison.Ordinal);
        Assert.Equal(("INBOX", 4u, false), _mail.Answered.Single());
    }

    [Fact]
    public async Task A_cancellation_or_ones_own_invitation_cannot_be_answered()
    {
        var cancelled = await ShowAsync(InvitationTests.Mail(InvitationTests.Meeting, "CANCEL"));
        Assert.Equal("Invitation_CancelTitle(Point sur la cuisine)", cancelled.InvitationTitle);
        Assert.False(cancelled.CanAnswerInvitation);

        cancelled.Clear();
        Assert.False(cancelled.HasInvitation);
        await cancelled.ShowAsync(_accounts.All[0] with { Address = "lea@example.org" }, "INBOX", Header(4));
        Assert.False(cancelled.CanAnswerInvitation);
    }

    [Fact]
    public async Task The_answer_comes_from_the_invited_alias()
    {
        var reader = await ShowAsync(InvitationTests.Mail(InvitationTests.Meeting.Replace("bob@example.org", "contact@example.org", StringComparison.Ordinal).Replace("Alice@example.org", "x@example.org", StringComparison.Ordinal)));
        var account = reader.Account! with { Aliases = [new MailAlias("contact@example.org", "Boutique")] };
        _accounts.Save(account);
        var composer = new ComposerViewModel(_accounts, new DraftStore(_paths), _mail, _shell, _dialogs, Files, new KeyStrings());
        Assert.True(await composer.AnswerInvitationAsync(reader.Content!, account, InvitationAnswer.Declined));
        await composer.SendAsync();
        Assert.Equal("contact@example.org", _mail.Sent.Single().From.Mailboxes.Single().Address);
        Assert.Equal(["contact@example.org"], Invitation.From(_mail.Sent.Single())!.Invited);
    }
}
