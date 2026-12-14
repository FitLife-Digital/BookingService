using BookingService.Domain;
using BookingService.Infrastructure;

namespace BookingService.Tests.Integration;

/// <summary>
/// Integrationstests af MongoBookingRepository mod en rigtig MongoDB.
/// Her testes det, som unit tests med Moq ikke kan: at databasen selv håndhæver BR05 og BR10.
/// </summary>
[Collection(MongoDbCollection.Name)]
[Trait("Category", "Integration")]
public class MongoBookingRepositoryTests
{
    private const string MemberId = "member-1";
    private const string ClassId = "class-1";
    private static readonly DateTimeOffset Now = new(2026, 12, 10, 12, 0, 0, TimeSpan.Zero);

    private readonly MongoDbFixture _fixture;

    public MongoBookingRepositoryTests(MongoDbFixture fixture) => _fixture = fixture;

    private async Task<MongoBookingRepository> NewRepositoryAsync()
    {
        var repository = new MongoBookingRepository(_fixture.NewDatabase());
        await repository.CreateIndexesAsync();
        return repository;
    }

    private static Booking NewBooking(string memberId = MemberId, string classId = ClassId) =>
        Booking.Create(memberId, classId, "Spinning", Now.AddHours(5), Now);

    // ---------------------------------------------------------------- Gem og hent

    [Fact]
    public async Task Insert_ThenGetById_ReturnsSameBooking()
    {
        var repo = await NewRepositoryAsync();
        var booking = NewBooking();

        Assert.True(await repo.TryInsertAsync(booking));
        Assert.False(string.IsNullOrEmpty(booking.Id)); // MongoDB har givet den et id

        var loaded = await repo.GetByIdAsync(booking.Id);

        Assert.NotNull(loaded);
        Assert.Equal(MemberId, loaded.MemberId);
        Assert.Equal(ClassId, loaded.ClassId);
        Assert.Equal("Spinning", loaded.ClassName);
        Assert.Equal(Now.AddHours(5), loaded.ClassStart);
        Assert.Equal(BookingStatus.Active, loaded.Status);
        Assert.Null(loaded.CancellationReason);
    }

    [Fact]
    public async Task GetById_InvalidId_ReturnsNull()
    {
        var repo = await NewRepositoryAsync();

        Assert.Null(await repo.GetByIdAsync("ikke-et-gyldigt-id"));
    }

    [Fact]
    public async Task Update_CancelledBooking_IsSavedWithReason()
    {
        var repo = await NewRepositoryAsync();
        var booking = NewBooking();
        await repo.TryInsertAsync(booking);

        booking.Cancel(CancellationReason.MemberCancelled, Now);
        await repo.UpdateAsync(booking);

        var loaded = await repo.GetByIdAsync(booking.Id);
        Assert.Equal(BookingStatus.Cancelled, loaded!.Status);
        Assert.Equal(CancellationReason.MemberCancelled, loaded.CancellationReason);
        Assert.Equal(Now, loaded.CancelledAt);
    }

    [Fact]
    public async Task GetByMember_FiltersOnMemberAndStatus()
    {
        var repo = await NewRepositoryAsync();
        var active = NewBooking(classId: "class-a");
        var cancelled = NewBooking(classId: "class-b");
        var otherMember = NewBooking(memberId: "member-2", classId: "class-a");
        await repo.TryInsertAsync(active);
        await repo.TryInsertAsync(cancelled);
        await repo.TryInsertAsync(otherMember);
        cancelled.Cancel(CancellationReason.MemberCancelled, Now);
        await repo.UpdateAsync(cancelled);

        var activeOnly = await repo.GetByMemberAsync(MemberId, BookingStatus.Active);
        var all = await repo.GetByMemberAsync(MemberId, status: null);

        Assert.Single(activeOnly);
        Assert.Equal("class-a", activeOnly[0].ClassId);
        Assert.Equal(2, all.Count);
    }

    [Fact]
    public async Task GetByClass_FiltersOnClassAndStatus()
    {
        var repo = await NewRepositoryAsync();
        var member1 = NewBooking(memberId: "member-1", classId: "class-a");
        var member2 = NewBooking(memberId: "member-2", classId: "class-a");
        var otherClass = NewBooking(memberId: "member-1", classId: "class-b");
        await repo.TryInsertAsync(member1);
        await repo.TryInsertAsync(member2);
        await repo.TryInsertAsync(otherClass);
        member2.Cancel(CancellationReason.MemberCancelled, Now);
        await repo.UpdateAsync(member2);

        var activeOnClassA = await repo.GetByClassAsync("class-a", BookingStatus.Active);
        var allOnClassA = await repo.GetByClassAsync("class-a", status: null);

        Assert.Single(activeOnClassA);
        Assert.Equal("member-1", activeOnClassA[0].MemberId);
        Assert.Equal(2, allOnClassA.Count);
    }

    // ---------------------------------------------------------------- BR05: dobbeltbooking

    [Fact]
    public async Task Insert_SecondActiveBookingSameMemberAndClass_IsRejected() // BR05
    {
        var repo = await NewRepositoryAsync();

        Assert.True(await repo.TryInsertAsync(NewBooking()));
        Assert.False(await repo.TryInsertAsync(NewBooking())); // det unikke index afviser den
    }

    [Fact]
    public async Task Insert_AfterCancellation_SameMemberCanBookAgain() // BR05 edge case
    {
        var repo = await NewRepositoryAsync();
        var first = NewBooking();
        await repo.TryInsertAsync(first);
        first.Cancel(CancellationReason.MemberCancelled, Now);
        await repo.UpdateAsync(first);

        // Indexet gælder kun aktive bookinger (partial index)
        Assert.True(await repo.TryInsertAsync(NewBooking()));
    }

    // ---------------------------------------------------------------- BR04/BR10: pladser

    [Fact]
    public async Task ReserveSeat_UpToCapacity_ThenRejects() // BR04
    {
        var repo = await NewRepositoryAsync();

        Assert.True(await repo.TryReserveSeatAsync(ClassId, capacity: 2));
        Assert.True(await repo.TryReserveSeatAsync(ClassId, capacity: 2));
        Assert.False(await repo.TryReserveSeatAsync(ClassId, capacity: 2));
        Assert.Equal(2, await repo.GetBookedCountAsync(ClassId));
    }

    [Fact]
    public async Task ReserveSeat_ManyConcurrentRequests_NeverExceedsCapacity() // BR10
    {
        var repo = await NewRepositoryAsync();
        const int capacity = 5;

        // 50 samtidige forsøg på at tage en af 5 pladser
        var attempts = Enumerable.Range(0, 50)
            .Select(_ => repo.TryReserveSeatAsync(ClassId, capacity));
        var results = await Task.WhenAll(attempts);

        Assert.Equal(capacity, results.Count(reserved => reserved));
        Assert.Equal(capacity, await repo.GetBookedCountAsync(ClassId));
    }

    [Fact]
    public async Task ReleaseSeat_DecrementsButNeverBelowZero() // BR11
    {
        var repo = await NewRepositoryAsync();
        await repo.TryReserveSeatAsync(ClassId, capacity: 10);

        await repo.ReleaseSeatAsync(ClassId);
        await repo.ReleaseSeatAsync(ClassId); // én frigivelse for meget

        Assert.Equal(0, await repo.GetBookedCountAsync(ClassId));
    }

    [Fact]
    public async Task GetBookedCount_UnknownClass_IsZero()
    {
        var repo = await NewRepositoryAsync();

        Assert.Equal(0, await repo.GetBookedCountAsync("ukendt-hold"));
    }
}
