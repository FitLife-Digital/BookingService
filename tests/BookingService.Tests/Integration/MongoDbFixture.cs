using MongoDB.Driver;
using Testcontainers.MongoDb;

namespace BookingService.Tests.Integration;

/// <summary>
/// Starter én rigtig MongoDB i en Docker-container for alle integrationstests
/// og stopper den igen bagefter. Kræver at Docker kører.
/// </summary>
public class MongoDbFixture : IAsyncLifetime
{
    private readonly MongoDbContainer _container = new MongoDbBuilder()
        .WithImage("mongo:8.0")
        .Build();

    public IMongoClient Client { get; private set; } = null!;

    public async Task InitializeAsync()
    {
        await _container.StartAsync();
        Client = new MongoClient(_container.GetConnectionString());
    }

    public async Task DisposeAsync() => await _container.DisposeAsync();

    /// <summary>Hver test får sin egen tomme database, så de ikke påvirker hinanden.</summary>
    public IMongoDatabase NewDatabase() => Client.GetDatabase($"booking_test_{Guid.NewGuid():N}");
}

[CollectionDefinition(Name)]
public class MongoDbCollection : ICollectionFixture<MongoDbFixture>
{
    public const string Name = "MongoDB";
}
