using BookingService.Application;

namespace BookingService.Infrastructure.Http;

public static class HttpClientDependencyInjection
{
    /// <summary>
    /// Registrerer HttpClients til ClassService og MemberService. Kaldes fra Program.cs med én linje:
    /// builder.Services.AddServiceClients(builder.Configuration);
    /// Adresserne læses fra ClassService:BaseUrl og MemberService:BaseUrl
    /// (miljøvariablerne ClassService__BaseUrl og MemberService__BaseUrl i compose).
    /// </summary>
    public static IServiceCollection AddServiceClients(this IServiceCollection services, IConfiguration configuration)
    {
        // Læses med det samme, så servicen stopper ved opstart, hvis en adresse mangler
        var classServiceUrl = BaseUrl(configuration, "ClassService");
        var memberServiceUrl = BaseUrl(configuration, "MemberService");

        services.AddHttpContextAccessor();
        services.AddTransient<BearerTokenHandler>();

        services.AddHttpClient<IClassClient, ClassServiceClient>(client => client.BaseAddress = classServiceUrl)
            .AddHttpMessageHandler<BearerTokenHandler>();

        services.AddHttpClient<IMemberClient, MemberServiceClient>(client => client.BaseAddress = memberServiceUrl)
            .AddHttpMessageHandler<BearerTokenHandler>();

        return services;
    }

    private static Uri BaseUrl(IConfiguration configuration, string service)
    {
        var value = configuration[$"{service}:BaseUrl"];
        if (string.IsNullOrWhiteSpace(value))
            throw new InvalidOperationException(
                $"{service}:BaseUrl mangler. Sæt miljøvariablen {service}__BaseUrl (fx http://{service.ToLowerInvariant()}:8080/).");

        // Afsluttende / er nødvendig, ellers fjerner HttpClient sidste del af stien
        return new Uri(value.EndsWith('/') ? value : value + "/");
    }
}
