using System.Text;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;

namespace QuaiMail.Core.Reading;

/// <summary>Désabonnement en un clic, sur demande de l'utilisateur seulement.</summary>
public interface IUnsubscriber
{
    /// <returns><c>true</c> si le site a accepté la demande.</returns>
    Task<bool> UnsubscribeAsync(Uri address, CancellationToken cancellationToken = default);
}

/// <summary>
/// Demande de la RFC 8058 : un POST « List-Unsubscribe=One-Click » à l'adresse donnée par le mail, et rien d'autre (ni cookie,
/// ni redirection suivie, ni information sur l'utilisateur ou l'ordinateur).
/// </summary>
public sealed class OneClickUnsubscriber : IUnsubscriber, IDisposable
{
    private readonly HttpClient _http;
    private readonly ILogger _logger;

    public OneClickUnsubscriber(HttpMessageHandler? handler = null, ILogger<OneClickUnsubscriber>? logger = null)
    {
        _http = new HttpClient(handler ?? new SocketsHttpHandler { AllowAutoRedirect = false, UseCookies = false }) { Timeout = TimeSpan.FromSeconds(20) };
        _logger = logger ?? NullLogger<OneClickUnsubscriber>.Instance;
    }

    public async Task<bool> UnsubscribeAsync(Uri address, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(address);
        if (!UnsubscribeInfo.IsPublicSite(address))
        {
            return false;
        }

        try
        {
            using var request = new HttpRequestMessage(HttpMethod.Post, address)
            {
                Content = new StringContent("List-Unsubscribe=One-Click", Encoding.ASCII, "application/x-www-form-urlencoded"),
            };
            request.Headers.UserAgent.ParseAdd("QuaiMail");
            using var response = await _http.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, cancellationToken).ConfigureAwait(false);
            _logger.LogInformation("Désabonnement en un clic : réponse {Status}", (int)response.StatusCode);
            return response.IsSuccessStatusCode;
        }
        catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException && !cancellationToken.IsCancellationRequested)
        {
            _logger.LogInformation("Désabonnement en un clic sans réponse ({Error})", ex.GetType().Name);
            return false;
        }
    }

    public void Dispose() => _http.Dispose();
}
