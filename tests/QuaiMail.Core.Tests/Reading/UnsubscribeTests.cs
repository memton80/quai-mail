using System.Net;
using MimeKit;
using QuaiMail.Core.Reading;

namespace QuaiMail.Core.Tests.Reading;

public sealed class UnsubscribeTests
{
    private static UnsubscribeInfo? Read(string? list, string? post = null)
    {
        var message = new MimeMessage { Body = new TextPart("plain") { Text = "Lettre" } };
        if (list is not null)
        {
            message.Headers.Add("List-Unsubscribe", list);
        }

        if (post is not null)
        {
            message.Headers.Add("List-Unsubscribe-Post", post);
        }

        return UnsubscribeInfo.From(message);
    }

    [Fact]
    public void The_ways_out_of_a_list_are_read_from_its_headers()
    {
        var both = Read("<mailto:quitter@liste.example?subject=stop>, <https://liste.example/u/123>", "List-Unsubscribe=One-Click")!;
        Assert.Equal("https://liste.example/u/123", both.OneClick?.AbsoluteUri);
        Assert.Equal(both.OneClick, both.Page);
        Assert.Equal("quitter@liste.example", both.Mail?.To);

        Assert.Null(Read("<https://liste.example/u/123>")!.OneClick);
        Assert.Null(Read(null));
        Assert.Null(Read("pas d'adresse"));
        Assert.Null(Read("<javascript:alert(1)>, <file:///c:/x>"));
    }

    [Theory]
    [InlineData("http://liste.example/u")]
    [InlineData("https://192.168.1.1/u")]
    [InlineData("https://[::1]/u")]
    [InlineData("https://routeur/u")]
    [InlineData("https://routeur.local/u")]
    [InlineData("https://liste.example:8443/u")]
    [InlineData("https://moi@liste.example/u")]
    public void One_click_only_calls_a_public_https_site(string address)
    {
        var info = Read($"<{address}>", "List-Unsubscribe=One-Click")!;
        Assert.Null(info.OneClick);
        Assert.NotNull(info.Page);
    }

    [Fact]
    public async Task The_request_says_nothing_but_the_wish_to_leave()
    {
        var handler = new RecordingHandler();
        using var unsubscriber = new OneClickUnsubscriber(handler);
        var ct = TestContext.Current.CancellationToken;

        Assert.True(await unsubscriber.UnsubscribeAsync(new Uri("https://liste.example/u/123?x=1"), ct));
        Assert.Equal("POST https://liste.example/u/123?x=1 | application/x-www-form-urlencoded | List-Unsubscribe=One-Click | User-Agent: QuaiMail", Assert.Single(handler.Requests));

        // Redirection (non suivie), refus, panne : pas accepté.
        foreach (var status in new[] { HttpStatusCode.Redirect, HttpStatusCode.NotFound })
        {
            handler.Status = status;
            Assert.False(await unsubscriber.UnsubscribeAsync(new Uri("https://liste.example/u"), ct));
        }

        handler.Status = null;
        Assert.False(await unsubscriber.UnsubscribeAsync(new Uri("https://liste.example/u"), ct));
        var asked = handler.Requests.Count;
        Assert.False(await unsubscriber.UnsubscribeAsync(new Uri("https://10.0.0.1/u"), ct));
        Assert.Equal(asked, handler.Requests.Count);
    }

    private sealed class RecordingHandler : HttpMessageHandler
    {
        public List<string> Requests { get; } = [];

        public HttpStatusCode? Status { get; set; } = HttpStatusCode.OK;

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            Requests.Add($"{request.Method} {request.RequestUri} | {request.Content!.Headers.ContentType!.MediaType} | {await request.Content.ReadAsStringAsync(cancellationToken)} | {string.Join(", ", request.Headers.Select(h => $"{h.Key}: {string.Join(' ', h.Value)}"))}");
            return Status is { } status ? new HttpResponseMessage(status) : throw new HttpRequestException("Panne (test).");
        }
    }
}
