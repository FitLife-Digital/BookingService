namespace BookingService.Infrastructure.Http;

/// <summary>
/// Sender brugerens JWT videre til ClassService og MemberService.
/// BookingService kalder de andre services på vegne af den bruger, der har kaldt /api/bookings,
/// så Authorization-headeren fra det indkommende request kopieres over i det udgående.
/// Det er nødvendigt, fordi MemberService kun lader et medlem se sit eget medlemskab.
/// </summary>
public class BearerTokenHandler : DelegatingHandler
{
    private readonly IHttpContextAccessor _httpContextAccessor;

    public BearerTokenHandler(IHttpContextAccessor httpContextAccessor)
    {
        _httpContextAccessor = httpContextAccessor;
    }

    protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
    {
        var authorization = _httpContextAccessor.HttpContext?.Request.Headers.Authorization.ToString();

        // Send kalderens JWT (Authorization: Bearer ...) med, hvis der er en
        if (!string.IsNullOrEmpty(authorization) && request.Headers.Authorization is null)
            request.Headers.TryAddWithoutValidation("Authorization", authorization);

        return base.SendAsync(request, cancellationToken);
    }
}
