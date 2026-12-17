using BookingService.Domain;

namespace BookingService.Application;

public interface IMemberDeletedHandler
{
    Task<int> HandleAsync(string memberId, CancellationToken ct = default);
}

/// <summary>
/// Håndterer hændelsen MemberDeleted fra MemberService (BR11, ADR 003).
/// Annullerer medlemmets aktive bookinger på hold, der ikke er startet, og frigiver pladserne.
/// Bookinger på hold, der er startet, bevares som historik.
///
/// Ligger i sin egen klasse (ikke i BookingManager), fordi den kun skal bruge databasen
/// og ikke HTTP-kald til MemberService og ClassService.
/// Idempotent: modtages samme event to gange, er der ingen aktive bookinger tilbage anden gang.
/// </summary>
public class MemberDeletedHandler : IMemberDeletedHandler
{
    private readonly IBookingRepository _repository;
    private readonly TimeProvider _time;

    public MemberDeletedHandler(IBookingRepository repository, TimeProvider time)
    {
        _repository = repository;
        _time = time;
    }

    /// <returns>Antal annullerede bookinger (bruges til logging).</returns>
    public async Task<int> HandleAsync(string memberId, CancellationToken ct = default)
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
