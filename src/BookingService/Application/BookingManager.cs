using BookingService.Domain;

namespace BookingService.Application;

public interface IBookingManager
{
    Task<Booking> CreateBookingAsync(string memberId, string classId, CancellationToken ct = default);
    Task<Booking> CancelBookingAsync(string bookingId, string requesterMemberId, bool requesterIsAdmin, CancellationToken ct = default);
    Task<IReadOnlyList<Booking>> GetMyBookingsAsync(string memberId, BookingStatus? status = BookingStatus.Active, CancellationToken ct = default);
    Task<Booking> GetBookingAsync(string bookingId, string requesterMemberId, bool requesterCanSeeAll, CancellationToken ct = default);
    Task<IReadOnlyList<Booking>> GetBookingsForClassAsync(string classId, BookingStatus? status, CancellationToken ct = default);
    Task<Availability> GetAvailabilityAsync(string classId, CancellationToken ct = default);
    Task<int> HandleMemberDeletedAsync(string memberId, CancellationToken ct = default);
}

/// <summary>
/// Applikationsservice for Booking-konteksten. Orkestrerer bookingprocessen
/// (trin 4–8 i DDD-analysen) og håndhæver forretningsreglerne.
///
/// BR01 (kun indloggede medlemmer) håndhæves i controlleren med [Authorize(Roles = "Member")],
/// og memberId kommer altid fra tokenet, aldrig fra request body.
/// </summary>
public class BookingManager : IBookingManager
{
    private readonly IBookingRepository _repository;
    private readonly IMemberClient _memberClient;
    private readonly IClassClient _classClient;
    private readonly TimeProvider _time;

    public BookingManager(IBookingRepository repository, IMemberClient memberClient,
        IClassClient classClient, TimeProvider time)
    {
        _repository = repository;
        _memberClient = memberClient;
        _classClient = classClient;
        _time = time;
    }

    public async Task<Booking> CreateBookingAsync(string memberId, string classId, CancellationToken ct = default)
    {
        var now = _time.GetUtcNow();

        // BR02: medlemmet skal have et aktivt medlemskab
        var membership = await _memberClient.GetMembershipAsync(memberId, ct);
        if (membership is null || !membership.IsActive)
            throw new BookingRuleException(BookingErrorCode.MembershipInactive,
                "Dit medlemskab er ikke aktivt.");

        // BR03: holdet skal findes
        var fitnessClass = await _classClient.GetClassAsync(classId, ct)
            ?? throw new BookingRuleException(BookingErrorCode.ClassNotFound, "Holdet findes ikke.");

        // BR07: man kan ikke booke et hold, der er startet
        if (fitnessClass.Start <= now)
            throw new BookingRuleException(BookingErrorCode.ClassStarted, "Holdet er allerede startet.");

        // BR05: samme medlem må ikke booke samme hold to gange
        if (await _repository.GetActiveAsync(memberId, classId, ct) is not null)
            throw new BookingRuleException(BookingErrorCode.AlreadyBooked,
                "Du har allerede booket dette hold.");

        // BR04 + BR10: reservér en plads atomisk, så holdet aldrig overbookes
        if (!await _repository.TryReserveSeatAsync(classId, fitnessClass.Capacity, ct))
            throw new BookingRuleException(BookingErrorCode.ClassFull, "Holdet er fuldt booket.");

        var booking = Booking.Create(memberId, classId, fitnessClass.Name, fitnessClass.Start, now);

        // BR05 ved samtidige requests: det unikke index fanger dubletten.
        // Så skal den reserverede plads gives tilbage.
        if (!await _repository.TryInsertAsync(booking, ct))
        {
            await _repository.ReleaseSeatAsync(classId, ct);
            throw new BookingRuleException(BookingErrorCode.AlreadyBooked,
                "Du har allerede booket dette hold.");
        }

        return booking;
    }

    public async Task<Booking> CancelBookingAsync(string bookingId, string requesterMemberId,
        bool requesterIsAdmin, CancellationToken ct = default)
    {
        var booking = await _repository.GetByIdAsync(bookingId, ct)
            ?? throw new BookingRuleException(BookingErrorCode.BookingNotFound, "Bookingen findes ikke.");

        var isOwner = booking.MemberId == requesterMemberId;
        if (!isOwner && !requesterIsAdmin)
            throw new BookingRuleException(BookingErrorCode.NotYourBooking, "Det er ikke din booking.");

        var reason = isOwner ? CancellationReason.MemberCancelled : CancellationReason.AdminCancelled;

        // BR06 håndhæves i entiteten
        booking.Cancel(reason, _time.GetUtcNow());

        await _repository.UpdateAsync(booking, ct);

        // BR11: afmelding frigiver en plads
        await _repository.ReleaseSeatAsync(booking.ClassId, ct);

        return booking;
    }

    public Task<IReadOnlyList<Booking>> GetMyBookingsAsync(string memberId,
        BookingStatus? status = BookingStatus.Active, CancellationToken ct = default)
        => _repository.GetByMemberAsync(memberId, status, ct);

    /// <summary>
    /// Henter én booking. Et medlem må kun se sine egne bookinger.
    /// Trænere og admins (requesterCanSeeAll) må se alle.
    /// </summary>
    public async Task<Booking> GetBookingAsync(string bookingId, string requesterMemberId,
        bool requesterCanSeeAll, CancellationToken ct = default)
    {
        var booking = await _repository.GetByIdAsync(bookingId, ct)
            ?? throw new BookingRuleException(BookingErrorCode.BookingNotFound, "Bookingen findes ikke.");

        if (!requesterCanSeeAll && booking.MemberId != requesterMemberId)
            throw new BookingRuleException(BookingErrorCode.NotYourBooking, "Det er ikke din booking.");

        return booking;
    }

    /// <summary>Deltagerliste for et hold (trænere og admins).</summary>
    public Task<IReadOnlyList<Booking>> GetBookingsForClassAsync(string classId, BookingStatus? status,
        CancellationToken ct = default)
        => _repository.GetByClassAsync(classId, status, ct);

    public async Task<Availability> GetAvailabilityAsync(string classId, CancellationToken ct = default)
    {
        var fitnessClass = await _classClient.GetClassAsync(classId, ct)
            ?? throw new BookingRuleException(BookingErrorCode.ClassNotFound, "Holdet findes ikke.");

        var booked = await _repository.GetBookedCountAsync(classId, ct);
        var available = Math.Max(0, fitnessClass.Capacity - booked);

        return new Availability(classId, fitnessClass.Capacity, booked, available);
    }

    /// <summary>
    /// Kaldes af RabbitMQ-lytteren, når MemberDeleted modtages (trin 6).
    /// Annullerer medlemmets aktive bookinger på hold, der ikke er startet, og frigiver pladserne (BR11).
    /// Bookinger på hold, der er startet, bevares som historik.
    /// Idempotent: modtages samme event to gange, er der ingen aktive bookinger tilbage anden gang.
    /// </summary>
    /// <returns>Antal annullerede bookinger (bruges til logging).</returns>
    public async Task<int> HandleMemberDeletedAsync(string memberId, CancellationToken ct = default)
    {
        var now = _time.GetUtcNow();
        var activeBookings = await _repository.GetByMemberAsync(memberId, BookingStatus.Active, ct);

        var cancelled = 0;
        foreach (var booking in activeBookings.Where(b => b.ClassStart > now))
        {
            booking.Cancel(CancellationReason.MemberDeleted, now);
            await _repository.UpdateAsync(booking, ct);
            await _repository.ReleaseSeatAsync(booking.ClassId, ct);
            cancelled++;
        }

        return cancelled;
    }
}
