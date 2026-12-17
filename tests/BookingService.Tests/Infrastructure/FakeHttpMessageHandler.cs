using System.Net;
using System.Text;

namespace BookingService.Tests.Infrastructure;

/// <summary>
/// Falsk HTTP-server til unit tests: returnerer et fast svar og husker det request, der blev sendt.
/// Så kan klienterne testes uden at ClassService og MemberService kører.
/// </summary>
public class FakeHttpMessageHandler : HttpMessageHandler
{
    private readonly HttpStatusCode _statusCode;
    private readonly string _json;

    public HttpRequestMessage? LastRequest { get; private set; }

    public FakeHttpMessageHandler(HttpStatusCode statusCode, string json = "")
    {
        _statusCode = statusCode;
        _json = json;
    }

    protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
    {
        LastRequest = request;
        return Task.FromResult(new HttpResponseMessage(_statusCode)
        {
            Content = new StringContent(_json, Encoding.UTF8, "application/json")
        });
    }

    /// <summary>HttpClient med samme BaseAddress-form som i Program.cs.</summary>
    public HttpClient CreateClient() => new(this) { BaseAddress = new Uri("http://service:8080/") };
}
