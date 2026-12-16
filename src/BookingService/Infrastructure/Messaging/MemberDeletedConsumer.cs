using Microsoft.Extensions.Options;
using RabbitMQ.Client;
using RabbitMQ.Client.Events;

namespace BookingService.Infrastructure.Messaging;

/// <summary>
/// Lytter på MemberDeleted fra MemberService via RabbitMQ (asynkron kommunikation, løs kobling).
/// Kører som baggrundsservice, så længe BookingService kører.
///
/// - Egen holdbar kø (booking.member-deleted) bundet til exchange fitlife.members / member.deleted
/// - Manuel ack: en besked fjernes først fra køen, når den er behandlet
/// - Prefetch 1: én besked ad gangen
/// - Prøver at forbinde igen, hvis RabbitMQ ikke er klar, når servicen starter.
///   Når forbindelsen er oprettet, genopretter RabbitMQ.Client den selv ved afbrydelser.
/// </summary>
public class MemberDeletedConsumer : BackgroundService
{
    private static readonly TimeSpan RetryDelay = TimeSpan.FromSeconds(5);

    private readonly RabbitMqSettings _settings;
    private readonly MemberDeletedMessageProcessor _processor;
    private readonly ILogger<MemberDeletedConsumer> _logger;

    private IConnection? _connection;
    private IChannel? _channel;

    public MemberDeletedConsumer(IOptions<RabbitMqSettings> settings, MemberDeletedMessageProcessor processor,
        ILogger<MemberDeletedConsumer> logger)
    {
        _settings = settings.Value;
        _processor = processor;
        _logger = logger;
    }

    /// <summary>True når køen er oprettet, og lytteren modtager beskeder. Bruges i integrationstest.</summary>
    public bool IsConsuming { get; private set; }

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        if (string.IsNullOrWhiteSpace(_settings.ConnectionString))
        {
            _logger.LogWarning("RabbitMQ:ConnectionString mangler. MemberDeleted-lytteren starter ikke.");
            return;
        }

        while (!stoppingToken.IsCancellationRequested && !IsConsuming)
        {
            try
            {
                await StartConsumingAsync(stoppingToken);
            }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
            {
                return;
            }
            catch (Exception ex)
            {
                _logger.LogWarning(ex, "Kunne ikke forbinde til RabbitMQ. Prøver igen om {Delay} sekunder.",
                    RetryDelay.TotalSeconds);
                await CloseAsync();
                try { await Task.Delay(RetryDelay, stoppingToken); }
                catch (OperationCanceledException) { return; }
            }
        }
    }

    private async Task StartConsumingAsync(CancellationToken ct)
    {
        var factory = new ConnectionFactory { Uri = new Uri(_settings.ConnectionString) };
        _connection = await factory.CreateConnectionAsync(ct);
        _channel = await _connection.CreateChannelAsync(cancellationToken: ct);

        // Samme exchange som MemberService erklærer (topic, durable)
        await _channel.ExchangeDeclareAsync(exchange: _settings.Exchange, type: ExchangeType.Topic,
            durable: true, cancellationToken: ct);

        // BookingService' egen holdbare kø, så beskeder bevares, mens servicen er nede
        await _channel.QueueDeclareAsync(queue: _settings.Queue, durable: true, exclusive: false,
            autoDelete: false, cancellationToken: ct);
        await _channel.QueueBindAsync(queue: _settings.Queue, exchange: _settings.Exchange,
            routingKey: _settings.RoutingKey, cancellationToken: ct);

        await _channel.BasicQosAsync(prefetchSize: 0, prefetchCount: 1, global: false, cancellationToken: ct);

        var consumer = new AsyncEventingBasicConsumer(_channel);
        consumer.ReceivedAsync += OnMessageReceivedAsync;
        await _channel.BasicConsumeAsync(queue: _settings.Queue, autoAck: false, consumer: consumer,
            cancellationToken: ct);

        IsConsuming = true;
        _logger.LogInformation("Lytter på {Exchange}/{RoutingKey} via køen {Queue}.",
            _settings.Exchange, _settings.RoutingKey, _settings.Queue);
    }

    private async Task OnMessageReceivedAsync(object sender, BasicDeliverEventArgs args)
    {
        var channel = _channel!;
        var outcome = await _processor.ProcessAsync(args.Body);

        switch (outcome)
        {
            case MessageOutcome.Ack:
                await channel.BasicAckAsync(args.DeliveryTag, multiple: false);
                break;
            case MessageOutcome.Reject:
                // Ugyldig besked: læg den ikke tilbage i køen, så den ikke blokerer de næste
                await channel.BasicNackAsync(args.DeliveryTag, multiple: false, requeue: false);
                break;
            case MessageOutcome.Retry:
                // Midlertidig fejl: vent lidt, og læg beskeden tilbage i køen
                await Task.Delay(RetryDelay);
                await channel.BasicNackAsync(args.DeliveryTag, multiple: false, requeue: true);
                break;
        }
    }

    public override async Task StopAsync(CancellationToken cancellationToken)
    {
        await base.StopAsync(cancellationToken);
        await CloseAsync();
    }

    private async Task CloseAsync()
    {
        IsConsuming = false;
        if (_channel is not null)
        {
            await _channel.DisposeAsync();
            _channel = null;
        }
        if (_connection is not null)
        {
            await _connection.DisposeAsync();
            _connection = null;
        }
    }
}
