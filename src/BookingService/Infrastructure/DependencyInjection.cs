using BookingService.Application;
using MongoDB.Driver;

namespace BookingService.Infrastructure;

public static class DependencyInjection
{
    /// <summary>
    /// Registrerer MongoDB og repositoriet. Connection string hentes i Program.cs
    /// (fra Vault, med miljøvariablen MONGODB_CONNECTION_STRING som reserve).
    /// </summary>
    public static IServiceCollection AddBookingPersistence(this IServiceCollection services,
        string connectionString, string databaseName)
    {
        if (string.IsNullOrWhiteSpace(connectionString))
            throw new InvalidOperationException("MongoDB connection string mangler.");

        // MongoClient er trådsikker og skal genbruges (singleton)
        services.AddSingleton<IMongoClient>(_ => new MongoClient(connectionString));

        // BookingService ejer sin egen database (database per service)
        services.AddSingleton(sp => sp.GetRequiredService<IMongoClient>().GetDatabase(databaseName));

        services.AddSingleton<MongoBookingRepository>();
        services.AddSingleton<IBookingRepository>(sp => sp.GetRequiredService<MongoBookingRepository>());
        services.AddSingleton(TimeProvider.System);

        // Opretter indexes, når servicen starter
        services.AddHostedService<MongoIndexInitializer>();

        return services;
    }
}

/// <summary>Opretter MongoDB-indexes ved opstart, så BR05 er beskyttet fra første request.</summary>
public class MongoIndexInitializer : IHostedService
{
    private readonly MongoBookingRepository _repository;
    private readonly ILogger<MongoIndexInitializer> _logger;

    public MongoIndexInitializer(MongoBookingRepository repository, ILogger<MongoIndexInitializer> logger)
    {
        _repository = repository;
        _logger = logger;
    }

    public async Task StartAsync(CancellationToken cancellationToken)
    {
        await _repository.CreateIndexesAsync(cancellationToken);
        _logger.LogInformation("MongoDB-indexes for BookingService er oprettet.");
    }

    public Task StopAsync(CancellationToken cancellationToken) => Task.CompletedTask;
}
