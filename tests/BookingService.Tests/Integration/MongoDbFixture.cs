using MongoDB.Driver;
using Testcontainers.MongoDb;

namespace BookingService.Tests.Integration;

/// <summary>
/// Starter én rigtig MongoDB i en Docker-container for alle integrationstests
/// og stopper den igen bagefter. Kræver at Docker kører.
/// Containeren startes først, når den første integrationstest beder om den,
/// så unit tests kan køre uden Docker.
/// </summary>
public sealed class MongoDbFixture
{
    private static readonly SemaphoreSlim Lock = new(1, 1);
    private static MongoDbFixture? _shared;

    private readonly MongoDbContainer _container = new MongoDbBuilder("mongo:8.0")
        .Build();

    public IMongoClient Client { get; private set; } = null!;

    private MongoDbFixture() { }

    /// <summary>Henter den fælles MongoDB-container og starter den første gang.</summary>
    public static async Task<MongoDbFixture> GetAsync()
    {
        await Lock.WaitAsync();
        try
        {
            if (_shared is null)
            {
                var fixture = new MongoDbFixture();
                await fixture._container.StartAsync();
                fixture.Client = new MongoClient(fixture._container.GetConnectionString());
                _shared = fixture;
            }

            return _shared;
        }
        finally
        {
            Lock.Release();
        }
    }

    /// <summary>Stopper containeren, når alle tests er kørt (kaldes fra <see cref="IntegrationTestSetup"/>).</summary>
    public static async Task DisposeSharedAsync()
    {
        if (_shared is not null)
        {
            await _shared._container.DisposeAsync();
            _shared = null;
        }
    }

    /// <summary>Hver test får sin egen tomme database, så de ikke påvirker hinanden.</summary>
    public IMongoDatabase NewDatabase() => Client.GetDatabase($"booking_test_{Guid.NewGuid():N}");
}

/// <summary>Rydder den fælles MongoDB-container op, når hele testkørslen er færdig.</summary>
[TestClass]
public class IntegrationTestSetup
{
    [AssemblyCleanup]
    public static async Task AssemblyCleanup() => await MongoDbFixture.DisposeSharedAsync();
}
