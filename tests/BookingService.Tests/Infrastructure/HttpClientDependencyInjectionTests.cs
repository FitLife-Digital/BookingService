using BookingService.Application;
using BookingService.Infrastructure.Http;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Moq;

namespace BookingService.Tests.Infrastructure;

/// <summary>
/// Tjekker registreringen i Program.cs: uden den kunne BookingsController ikke oprettes
/// ("Unable to resolve service for type IBookingManager").
/// </summary>
[TestClass]
public class HttpClientDependencyInjectionTests
{
    private static IConfiguration Config(string? classUrl, string? memberUrl) =>
        new ConfigurationBuilder()
            .AddInMemoryCollection(new Dictionary<string, string?>
            {
                ["ClassService:BaseUrl"] = classUrl,
                ["MemberService:BaseUrl"] = memberUrl
            })
            .Build();

    [TestMethod]
    public void AddServiceClients_BookingManagerCanBeResolved()
    {
        var services = new ServiceCollection();
        services.AddSingleton(Mock.Of<IBookingRepository>());
        services.AddSingleton(TimeProvider.System);

        // Samme to linjer som i Program.cs
        services.AddServiceClients(Config("http://classservice:8080/", "http://memberservice:8080"));
        services.AddScoped<IBookingManager, BookingManager>();

        using var provider = services.BuildServiceProvider();
        using var scope = provider.CreateScope();

        Assert.IsInstanceOfType<BookingManager>(scope.ServiceProvider.GetRequiredService<IBookingManager>());
        Assert.IsInstanceOfType<ClassServiceClient>(scope.ServiceProvider.GetRequiredService<IClassClient>());
        Assert.IsInstanceOfType<MemberServiceClient>(scope.ServiceProvider.GetRequiredService<IMemberClient>());
    }

    [TestMethod]
    public void AddServiceClients_MissingBaseUrl_FailsAtStartup()
    {
        var services = new ServiceCollection();

        Assert.ThrowsExactly<InvalidOperationException>(() =>
            services.AddServiceClients(Config(classUrl: null, memberUrl: "http://memberservice:8080/")));
    }
}
