using BookingService.Domain;

namespace BookingService.Application;

// ---------------------------------------------------------------------------
// Data, som BookingService får fra de andre services.
// Det er kun de felter, Booking-konteksten har brug for (anti-corruption layer).
// ---------------------------------------------------------------------------

/// <summary>Svar fra MemberService GET /api/members/{id}/membership.</summary>
public record MembershipInfo(string MemberId, bool IsActive);

/// <summary>Svar fra ClassService GET /api/classes/{id}.</summary>
public record ClassInfo(string Id, string Name, DateTimeOffset Start, DateTimeOffset End, int Capacity);

/// <summary>Ledige pladser på et hold. availableSpots er aldrig negativ (BR10).</summary>
public record Availability(string ClassId, int Capacity, int BookedCount, int AvailableSpots);

// ---------------------------------------------------------------------------
// Porte (interfaces). Implementeres i trin 2 (MongoDB) og trin 5 (HttpClient).
// I unit tests mockes de med Moq.
// ---------------------------------------------------------------------------

public interface IMemberClient
{
    /// <summary>Returnerer null, hvis medlemmet ikke findes.</summary>
    Task<MembershipInfo?> GetMembershipAsync(string memberId, CancellationToken ct = default);
}

public interface IClassClient
{
    /// <summary>Returnerer null, hvis holdet ikke findes.</summary>
    Task<ClassInfo?> GetClassAsync(string classId, CancellationToken ct = default);
}

public interface IBookingRepository
{
    Task<Booking?> GetByIdAsync(string bookingId, CancellationToken ct = default);
    Task<Booking?> GetActiveAsync(string memberId, string classId, CancellationToken ct = default);
    Task<IReadOnlyList<Booking>> GetByMemberAsync(string memberId, BookingStatus? status, CancellationToken ct = default);

    /// <summary>Bookinger på ét hold, fx til trænerens deltagerliste.</summary>
    Task<IReadOnlyList<Booking>> GetByClassAsync(string classId, BookingStatus? status, CancellationToken ct = default);

    /// <summary>
    /// Gemmer en ny booking. Returnerer false, hvis det unikke index på
    /// {memberId, classId} for aktive bookinger blev ramt (samtidig dobbeltbooking, BR05).
    /// </summary>
    Task<bool> TryInsertAsync(Booking booking, CancellationToken ct = default);

    Task UpdateAsync(Booking booking, CancellationToken ct = default);

    /// <summary>
    /// Reserverer én plads atomisk: lykkes kun, hvis bookedCount &lt; capacity (BR04, BR10).
    /// I MongoDB: findOneAndUpdate med filter bookedCount &lt; capacity og $inc: { bookedCount: 1 }.
    /// </summary>
    Task<bool> TryReserveSeatAsync(string classId, int capacity, CancellationToken ct = default);

    /// <summary>Frigiver én plads (BR11). bookedCount må aldrig blive negativ.</summary>
    Task ReleaseSeatAsync(string classId, CancellationToken ct = default);

    Task<int> GetBookedCountAsync(string classId, CancellationToken ct = default);
}
