using System.Text;
using System.Text.Json;
using BookingService.Application;
using BookingService.Domain;
using BookingService.Infrastructure;
using BookingService.Infrastructure.Messaging;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using RabbitMQ.Client;
using Testcontainers.RabbitMq;

namespace BookingService.Tests.Integration;

/// <summary>Starter én rigtig RabbitMQ i Docker til integrationstestene.</summary>
public class RabbitMqFixture
{
    private readonly RabbitMqContainer _container = new RabbitMqBuilder("rabbitmq:4-management").Build();

    public string ConnectionString => _container.GetConnectionString();

    public Task InitializeAsync() => _container.StartAsync();

    public async Task DisposeAsync() => await _container.DisposeAsync();
}

/// <summary>
/// Hele kæden for BR11 mod rigtig RabbitMQ og MongoDB: en MemberDeleted-besked sendes præcis
/// som MemberService gør, og BookingService annullerer medlemmets booking og frigiver pladsen.
/// </summary>
[TestClass]
[TestCategory("Integration")]
public class MemberDeletedConsumerTests
{
    private const string MemberId = "6750c0f1a2b3c4d5e6f70822";
    private const string ClassId = "class-1";
    private static readonly TimeSpan Timeout = TimeSpan.FromSeconds(20);

    private static MongoDbFixture _mongo = null!;
    private static RabbitMqFixture _rabbit = null!;

    [ClassInitialize]
    public static async Task ClassInitialize(TestContext _)
    {
        _mongo = await MongoDbFixture.GetAsync();
        _rabbit = new RabbitMqFixture();
        await _rabbit.InitializeAsync();
    }

    [ClassCleanup]
    public static async Task ClassCleanup()
    {
        if (_rabbit is not null)
            await _rabbit.DisposeAsync();
    }

    private RabbitMqSettings Settings(string queue) => new()
    {
        ConnectionString = _rabbit.ConnectionString,
        Exchange = "fitlife.members",
        RoutingKey = "member.deleted",
        Queue = queue // egen kø per test, så testene ikke påvirker hinanden
    };

    /// <summary>Sender en besked på samme måde som MemberService' MemberEventPublisher.</summary>
    private async Task PublishAsync(object message, RabbitMqSettings settings)
    {
        var factory = new ConnectionFactory { Uri = new Uri(settings.ConnectionString) };
        await using var connection = await factory.CreateConnectionAsync();
        await using var channel = await connection.CreateChannelAsync();

        await channel.ExchangeDeclareAsync(exchange: settings.Exchange, type: ExchangeType.Topic, durable: true);
        var body = JsonSerializer.SerializeToUtf8Bytes(message,
            new JsonSerializerOptions { PropertyNamingPolicy = JsonNamingPolicy.CamelCase });
        var properties = new BasicProperties { Persistent = true, ContentType = "application/json" };

        await channel.BasicPublishAsync(exchange: settings.Exchange, routingKey: settings.RoutingKey,
            mandatory: true, basicProperties: properties, body: body);
    }

    private static object MemberDeletedMessage(string memberId) => new
    {
        EventId = Guid.NewGuid(),
        EventType = "MemberDeleted",
        EventVersion = "1.0.0",
        OccurredAt = DateTime.UtcNow,
        Source = "MemberService",
        CorrelationId = "test",
        Data = new { MemberId = memberId, DeletedBy = "admin-1" }
    };

    private static async Task WaitUntilAsync(Func<Task<bool>> condition)
    {
        var deadline = DateTime.UtcNow + Timeout;
        while (DateTime.UtcNow < deadline)
        {
            if (await condition()) return;
            await Task.Delay(200);
        }
        throw new TimeoutException("Betingelsen blev ikke opfyldt inden for tidsgrænsen.");
    }

    private async Task<(MemberDeletedConsumer Consumer, MongoBookingRepository Repository)> StartAsync(RabbitMqSettings settings)
    {
        var repository = new MongoBookingRepository(_mongo.NewDatabase());
        await repository.CreateIndexesAsync();

        var handler = new MemberDeletedHandler(repository, TimeProvider.System);
        var processor = new MemberDeletedMessageProcessor(handler, NullLogger<MemberDeletedMessageProcessor>.Instance);
        var consumer = new MemberDeletedConsumer(Options.Create(settings), processor,
            NullLogger<MemberDeletedConsumer>.Instance);

        await consumer.StartAsync(CancellationToken.None);
        await WaitUntilAsync(() => Task.FromResult(consumer.IsConsuming));
        return (consumer, repository);
    }

    private static Booking FutureBooking(string memberId) =>
        Booking.Create(memberId, ClassId, "Spinning", DateTimeOffset.UtcNow.AddDays(1), DateTimeOffset.UtcNow);

    [TestMethod]
    public async Task MemberDeletedMessage_CancelsBookingAndReleasesSeat() // BR11, hele kæden
    {
        var settings = Settings("test-cancel");
        var (consumer, repository) = await StartAsync(settings);
        try
        {
            var booking = FutureBooking(MemberId);
            await repository.TryReserveSeatAsync(ClassId, capacity: 10);
            await repository.TryInsertAsync(booking);

            await PublishAsync(MemberDeletedMessage(MemberId), settings);

            await WaitUntilAsync(async () =>
                (await repository.GetByIdAsync(booking.Id))!.Status == BookingStatus.Cancelled);

            var cancelled = await repository.GetByIdAsync(booking.Id);
            Assert.AreEqual(CancellationReason.MemberDeleted, cancelled!.CancellationReason);
            Assert.AreEqual(0, await repository.GetBookedCountAsync(ClassId));
        }
        finally
        {
            await consumer.StopAsync(CancellationToken.None);
        }
    }

    [TestMethod]
    public async Task InvalidMessage_IsRejectedAndNextMessageIsStillProcessed() // poison message
    {
        var settings = Settings("test-poison");
        var (consumer, repository) = await StartAsync(settings);
        try
        {
            var booking = FutureBooking(MemberId);
            await repository.TryReserveSeatAsync(ClassId, capacity: 10);
            await repository.TryInsertAsync(booking);

            // Først en ugyldig besked, derefter en gyldig. Den ugyldige må ikke blokere køen.
            await PublishAsync(MemberDeletedMessage("ugyldigt-id"), settings);
            await PublishAsync(MemberDeletedMessage(MemberId), settings);

            await WaitUntilAsync(async () =>
                (await repository.GetByIdAsync(booking.Id))!.Status == BookingStatus.Cancelled);
        }
        finally
        {
            await consumer.StopAsync(CancellationToken.None);
        }
    }

    [TestMethod]
    public async Task MessageSentWhileServiceIsDown_IsProcessedAfterRestart() // resiliens: holdbar kø
    {
        var settings = Settings("test-restart");

        // Start og stop lytteren én gang, så køen findes (som når BookingService har kørt før)
        var (firstConsumer, repository) = await StartAsync(settings);
        var booking = FutureBooking(MemberId);
        await repository.TryReserveSeatAsync(ClassId, capacity: 10);
        await repository.TryInsertAsync(booking);
        await firstConsumer.StopAsync(CancellationToken.None);

        // Medlemmet slettes, mens BookingService er nede
        await PublishAsync(MemberDeletedMessage(MemberId), settings);

        // BookingService starter igen og behandler beskeden fra køen
        var handler = new MemberDeletedHandler(repository, TimeProvider.System);
        var processor = new MemberDeletedMessageProcessor(handler, NullLogger<MemberDeletedMessageProcessor>.Instance);
        var secondConsumer = new MemberDeletedConsumer(Options.Create(settings), processor,
            NullLogger<MemberDeletedConsumer>.Instance);
        await secondConsumer.StartAsync(CancellationToken.None);
        try
        {
            await WaitUntilAsync(async () =>
                (await repository.GetByIdAsync(booking.Id))!.Status == BookingStatus.Cancelled);
        }
        finally
        {
            await secondConsumer.StopAsync(CancellationToken.None);
        }
    }
}
