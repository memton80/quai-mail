using QuaiMail.Core.Reading;

namespace QuaiMail.Core.Tests.ViewModels;

/// <summary>« Se désabonner » : jamais sans confirmation, en un clic seulement si l'expéditeur est confirmé.</summary>
public sealed partial class MailViewModelsTests
{
    private sealed class FakeUnsubscriber : IUnsubscriber
    {
        public List<Uri> Asked { get; } = [];

        public bool Accepts { get; set; } = true;

        public Task<bool> UnsubscribeAsync(Uri address, CancellationToken cancellationToken = default)
        {
            Asked.Add(address);
            return Task.FromResult(Accepts);
        }
    }

    private readonly FakeUnsubscriber _unsubscriber = new();

    private const string Confirmed = "Authentication-Results: mx.example.org; dmarc=pass header.from=liste.example\n";

    private static MimeKit.MimeMessage Letter(string headers) =>
        Raw(headers + "Received: from a by b; Tue, 1 Dec 2026 08:00:00 +0000\nFrom: Lettre <lettre@liste.example>\nSubject: Lettre\n\nBonjour.\n");

    [Fact]
    public async Task One_click_is_confirmed_and_only_for_an_authenticated_sender()
    {
        const string oneClick = "List-Unsubscribe: <https://liste.example/u/1>\nList-Unsubscribe-Post: List-Unsubscribe=One-Click\n";
        var reader = await ShowAsync(Letter(Confirmed + oneClick));
        Assert.True(reader.CanUnsubscribe);
        Assert.Empty(_unsubscriber.Asked);

        _dialogs.ConfirmAnswer = false;
        await reader.UnsubscribeAsync();
        Assert.Equal(("Unsubscribe_Title", "Unsubscribe_Message(Lettre <lettre@liste.example>,liste.example)"), (_dialogs.Confirmations[^1].Title, _dialogs.Confirmations[^1].Message));
        Assert.Empty(_unsubscriber.Asked);

        _dialogs.ConfirmAnswer = true;
        await reader.UnsubscribeAsync();
        Assert.Equal("https://liste.example/u/1", Assert.Single(_unsubscriber.Asked).AbsoluteUri);
        Assert.Equal("Unsubscribe_Done(liste.example)", reader.SaveStatus);
        Assert.Empty(Launcher.Opened);

        // Refusé par le site : sa page, dans le navigateur, après confirmation.
        _unsubscriber.Accepts = false;
        await reader.UnsubscribeAsync();
        Assert.Equal("Unsubscribe_Refused(liste.example)", reader.SaveStatus);
        Assert.Equal("https://liste.example/u/1", Assert.Single(Launcher.Opened).AbsoluteUri);
    }

    [Fact]
    public async Task Without_authentication_nothing_is_called_in_silence()
    {
        var reader = await ShowAsync(Letter("List-Unsubscribe: <https://liste.example/u/1>\nList-Unsubscribe-Post: List-Unsubscribe=One-Click\n"));
        await reader.UnsubscribeAsync();
        Assert.Empty(_unsubscriber.Asked);
        Assert.Single(Launcher.Opened);
    }

    [Fact]
    public async Task By_mail_a_draft_is_prepared_and_the_user_sends_it()
    {
        var reader = await ShowAsync(Letter(Confirmed + "List-Unsubscribe: <mailto:quitter@liste.example?subject=stop>\n"));
        var prepared = new List<string>();
        reader.Compose = (link, _) =>
        {
            prepared.Add($"{link.To} {link.Subject}");
            return Task.FromResult(true);
        };
        await reader.UnsubscribeAsync();
        Assert.Equal(["quitter@liste.example stop"], prepared);
        Assert.Empty(_mail.Sent);
        Assert.Empty(_unsubscriber.Asked);
    }
}
