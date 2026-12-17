namespace BookingService.Domain;

/// <summary>
/// Aggregate root i Booking-konteksten: ét medlems reservation på ét hold.
/// Reglerne for afmelding (BR06) ligger her i entiteten, så de ikke kan omgås.
/// </summary>
public class Booking
{
    public string Id { get; set; } = string.Empty;
    public string MemberId { get; private set; } = string.Empty;
    public string ClassId { get; private set; } = string.Empty;

    /// <summary>Kopi af holdets navn, så "Mine bookinger" kan vises uden kald til ClassService.</summary>
    public string ClassName { get; private set; } = string.Empty;

    /// <summary>Kopi af holdets starttidspunkt. Bruges til BR06.</summary>
    public DateTimeOffset ClassStart { get; private set; }

    public BookingStatus Status { get; private set; }
    public CancellationReason? CancellationReason { get; private set; }
    public DateTimeOffset CreatedAt { get; private set; }
    public DateTimeOffset? CancelledAt { get; private set; }

    // Bruges af MongoDB-driveren ved indlæsning (trin 2).
    private Booking() { }

    /// <summary>Opretter en ny aktiv booking.</summary>
    public static Booking Create(string memberId, string classId, string className,
        DateTimeOffset classStart, DateTimeOffset now)
    {
        if (string.IsNullOrWhiteSpace(memberId))
            throw new ArgumentException("MemberId mangler.", nameof(memberId));
        if (string.IsNullOrWhiteSpace(classId))
            throw new ArgumentException("ClassId mangler.", nameof(classId));

        return new Booking
        {
            MemberId = memberId,
            ClassId = classId,
            ClassName = className,
            ClassStart = classStart,
            Status = BookingStatus.Active,
            CreatedAt = now
        };
    }

    public bool IsActive => Status == BookingStatus.Active;

    /// <summary>
    /// Annullerer bookingen.
    /// BR06: et medlem eller en admin kan kun afmelde, før holdet starter.
    /// Når et medlem slettes, annulleres bookingen uanset hvad.
    /// </summary>
    public void Cancel(CancellationReason reason, DateTimeOffset now)
    {
        if (Status == BookingStatus.Cancelled)
            throw new BookingRuleException(BookingErrorCode.AlreadyCancelled,
                "Bookingen er allerede annulleret.");

        if (reason != Domain.CancellationReason.MemberDeleted && ClassStart <= now)
            throw new BookingRuleException(BookingErrorCode.ClassStarted,
                "Holdet er startet, så bookingen kan ikke afmeldes.");

        Status = BookingStatus.Cancelled;
        CancellationReason = reason;
        CancelledAt = now;
    }
}
