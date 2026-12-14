using BookingService.Application;
using BookingService.Domain;

namespace BookingService.Dtos;

/// <summary>Request til POST /api/bookings. memberId kommer fra tokenet, ikke fra body.</summary>
public record CreateBookingRequest(string ClassId);

/// <summary>En booking, som den returneres i API'et (jf. Booking-skemaet i kontrakten).</summary>
public record BookingResponse(
    string Id,
    string MemberId,
    string ClassId,
    string? ClassName,
    DateTimeOffset? ClassStart,
    string Status,
    string? CancellationReason,
    DateTimeOffset CreatedAt,
    DateTimeOffset? CancelledAt)
{
    public static BookingResponse From(Booking b) => new(
        b.Id, b.MemberId, b.ClassId, b.ClassName, b.ClassStart,
        b.Status.ToString(), b.CancellationReason?.ToString(),
        b.CreatedAt, b.CancelledAt);
}

/// <summary>Ledige pladser på et hold (jf. Availability-skemaet i kontrakten).</summary>
public record AvailabilityResponse(string ClassId, int Capacity, int BookedCount, int AvailableSpots)
{
    public static AvailabilityResponse From(Availability a) =>
        new(a.ClassId, a.Capacity, a.BookedCount, a.AvailableSpots);
}
