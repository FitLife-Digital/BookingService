namespace BookingService.Infrastructure.Messaging;

/// <summary>
/// Beskeden, MemberService sender, når et medlem slettes.
/// Følger fitlife-docs/contracts/events/member-deleted.v1.schema.json og MemberService' MemberDeletedEvent.
/// Felterne er nullable, så en ufuldstændig besked kan valideres og afvises i stedet for at crashe.
/// </summary>
public record MemberDeletedEvent(
    Guid EventId,
    string? EventType,
    string? EventVersion,
    DateTimeOffset OccurredAt,
    string? Source,
    string? CorrelationId,
    MemberDeletedData? Data);

public record MemberDeletedData(string? MemberId, string? DeletedBy);

/// <summary>RabbitMQ-indstillinger. Samme navne som i MemberService (sektionen "RabbitMQ").</summary>
public class RabbitMqSettings
{
    public const string SectionName = "RabbitMQ";

    /// <summary>Fx amqp://guest:guest@rabbitmq:5672. Sættes med miljøvariablen RabbitMQ__ConnectionString.</summary>
    public string ConnectionString { get; set; } = string.Empty;

    public string Exchange { get; set; } = "fitlife.members";
    public string RoutingKey { get; set; } = "member.deleted";

    /// <summary>BookingService' egen kø. Holdbar, så beskeder bevares, mens servicen er nede.</summary>
    public string Queue { get; set; } = "booking.member-deleted";
}
