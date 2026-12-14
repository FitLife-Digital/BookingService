using BookingService.Application;
using BookingService.Domain;
using MongoDB.Bson;
using MongoDB.Driver;

namespace BookingService.Infrastructure;

/// <summary>
/// Antal optagne pladser på ét hold. Ét dokument per hold i collection "classSeats".
/// _id er holdets id fra ClassService.
/// </summary>
public class ClassSeats
{
    public string Id { get; set; } = string.Empty;
    public int BookedCount { get; set; }
}

/// <summary>
/// MongoDB-implementering af IBookingRepository.
///
/// Beskyttelse mod overbooking (BR04, BR10) og dobbeltbooking (BR05) ligger i databasen,
/// så den også virker, når flere instanser af BookingService kører samtidig:
/// - Pladser reserveres med én atomisk opdatering, der kun lykkes, hvis bookedCount &lt; capacity
/// - Et unikt index på {memberId, classId} for aktive bookinger afviser dubletter
/// </summary>
public class MongoBookingRepository : IBookingRepository
{
    public const string BookingsCollection = "bookings";
    public const string SeatsCollection = "classSeats";
    public const string UniqueActiveBookingIndex = "ux_member_class_active";

    private readonly IMongoCollection<Booking> _bookings;
    private readonly IMongoCollection<ClassSeats> _seats;

    public MongoBookingRepository(IMongoDatabase database)
    {
        MongoMappings.Register();
        _bookings = database.GetCollection<Booking>(BookingsCollection);
        _seats = database.GetCollection<ClassSeats>(SeatsCollection);
    }

    /// <summary>Opretter indexes. Kaldes ved opstart (MongoIndexInitializer). Kan kaldes flere gange.</summary>
    public async Task CreateIndexesAsync(CancellationToken ct = default)
    {
        // BR05: et medlem kan kun have én AKTIV booking per hold.
        // Partial index: annullerede bookinger tæller ikke med, så man kan booke igen efter afmelding.
        var uniqueActive = new CreateIndexModel<Booking>(
            Builders<Booking>.IndexKeys.Ascending(b => b.MemberId).Ascending(b => b.ClassId),
            new CreateIndexOptions<Booking>
            {
                Name = UniqueActiveBookingIndex,
                Unique = true,
                PartialFilterExpression = Builders<Booking>.Filter.Eq(b => b.Status, BookingStatus.Active)
            });

        // Hurtig opslag af "mine bookinger" og bookinger på et hold
        var byMember = new CreateIndexModel<Booking>(
            Builders<Booking>.IndexKeys.Ascending(b => b.MemberId).Ascending(b => b.ClassStart));
        var byClass = new CreateIndexModel<Booking>(
            Builders<Booking>.IndexKeys.Ascending(b => b.ClassId));

        await _bookings.Indexes.CreateManyAsync(new[] { uniqueActive, byMember, byClass }, ct);
    }

    public async Task<Booking?> GetByIdAsync(string bookingId, CancellationToken ct = default)
    {
        // Et ugyldigt id kan ikke findes, og skal give 404 i stedet for en exception
        if (!ObjectId.TryParse(bookingId, out _)) return null;

        return await _bookings.Find(b => b.Id == bookingId).FirstOrDefaultAsync(ct);
    }

    public async Task<Booking?> GetActiveAsync(string memberId, string classId, CancellationToken ct = default)
    {
        return await _bookings
            .Find(b => b.MemberId == memberId && b.ClassId == classId && b.Status == BookingStatus.Active)
            .FirstOrDefaultAsync(ct);
    }

    public async Task<IReadOnlyList<Booking>> GetByMemberAsync(string memberId, BookingStatus? status,
        CancellationToken ct = default)
    {
        var filter = Builders<Booking>.Filter.Eq(b => b.MemberId, memberId);
        if (status.HasValue)
            filter &= Builders<Booking>.Filter.Eq(b => b.Status, status.Value);

        return await _bookings.Find(filter).SortBy(b => b.ClassStart).ToListAsync(ct);
    }

    public async Task<IReadOnlyList<Booking>> GetByClassAsync(string classId, BookingStatus? status,
        CancellationToken ct = default)
    {
        var filter = Builders<Booking>.Filter.Eq(b => b.ClassId, classId);
        if (status.HasValue)
            filter &= Builders<Booking>.Filter.Eq(b => b.Status, status.Value);

        return await _bookings.Find(filter).SortBy(b => b.CreatedAt).ToListAsync(ct);
    }

    public async Task<bool> TryInsertAsync(Booking booking, CancellationToken ct = default)
    {
        try
        {
            await _bookings.InsertOneAsync(booking, cancellationToken: ct);
            return true;
        }
        catch (MongoWriteException ex) when (ex.WriteError?.Category == ServerErrorCategory.DuplicateKey)
        {
            // Det unikke index blev ramt: medlemmet har allerede en aktiv booking (BR05)
            return false;
        }
    }

    public async Task UpdateAsync(Booking booking, CancellationToken ct = default)
    {
        await _bookings.ReplaceOneAsync(b => b.Id == booking.Id, booking, cancellationToken: ct);
    }

    public async Task<bool> TryReserveSeatAsync(string classId, int capacity, CancellationToken ct = default)
    {
        // Filteret matcher kun, hvis der er en ledig plads. $inc sker i samme atomiske operation,
        // så to samtidige requests aldrig kan tage den sidste plads begge to (BR10).
        var filter = Builders<ClassSeats>.Filter.Eq(s => s.Id, classId)
                   & Builders<ClassSeats>.Filter.Lt(s => s.BookedCount, capacity);
        var update = Builders<ClassSeats>.Update.Inc(s => s.BookedCount, 1);
        var options = new UpdateOptions { IsUpsert = true };

        // Første booking på et hold opretter dokumentet (upsert).
        // Hvis to første-bookinger kommer samtidig, får den ene en duplicate key-fejl.
        // Så prøves der én gang til, og nu findes dokumentet.
        for (var attempt = 1; attempt <= 2; attempt++)
        {
            try
            {
                var result = await _seats.UpdateOneAsync(filter, update, options, ct);
                return result.MatchedCount > 0 || result.UpsertedId is not null;
            }
            catch (MongoWriteException ex) when (ex.WriteError?.Category == ServerErrorCategory.DuplicateKey)
            {
                // Dokumentet findes, men filteret matchede ikke: enten er holdet fuldt,
                // eller det var et samtidigt upsert. Ved andet forsøg betyder det: fuldt.
                if (attempt == 2) return false;
            }
        }

        return false;
    }

    public async Task ReleaseSeatAsync(string classId, CancellationToken ct = default)
    {
        // bookedCount må aldrig blive negativ
        var filter = Builders<ClassSeats>.Filter.Eq(s => s.Id, classId)
                   & Builders<ClassSeats>.Filter.Gt(s => s.BookedCount, 0);
        var update = Builders<ClassSeats>.Update.Inc(s => s.BookedCount, -1);

        await _seats.UpdateOneAsync(filter, update, cancellationToken: ct);
    }

    public async Task<int> GetBookedCountAsync(string classId, CancellationToken ct = default)
    {
        var seats = await _seats.Find(s => s.Id == classId).FirstOrDefaultAsync(ct);
        return seats?.BookedCount ?? 0;
    }
}
