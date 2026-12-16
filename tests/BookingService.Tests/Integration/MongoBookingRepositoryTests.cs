using BookingService.Domain;
using BookingService.Infrastructure;

namespace BookingService.Tests.Integration;

/// <summary>
/// Integrationstests af MongoBookingRepository mod en rigtig MongoDB.
/// Her testes det, som unit tests med Moq ikke kan: at databasen selv håndhæver BR05 og BR10.
/// </summary>
[TestClass]
[TestCategory("Integration")]
public class MongoBookingRepositoryTests
{
    private const string MemberId = "member-1";
    private const string ClassId = "class-1";
    private static readonly DateTimeOffset Now = new(2026, 12, 10, 12, 0, 0, TimeSpan.Zero);

    private static MongoDbFixture _fixture = null!;

    [ClassInitialize]
    public static async Task ClassInitialize(TestContext _) => _fixture = await MongoDbFixture.GetAsync();

    private async Task<MongoBookingRepository> NewRepositoryAsync()
    {
        var repository = new MongoBookingRepository(_fixture.NewDatabase());
        await repository.CreateIndexesAsync();
        return repository;
    }

    private static Booking NewBooking(string memberId = MemberId, string classId = ClassId) =>
        Booking.Create(memberId, classId, "Spinning", Now.AddHours(5), Now);

    // ---------------------------------------------------------------- Gem og hent

    [TestMethod]
    public async Task Insert_ThenGetById_ReturnsSameBooking()
    {
        var repo = await NewRepositoryAsync();
        var booking = NewBooking();

        Assert.IsTrue(await repo.TryInsertAsync(booking));
        Assert.IsFalse(string.IsNullOrEmpty(booking.Id)); // MongoDB har givet den et id

        var loaded = await repo.GetByIdAsync(booking.Id);

        Assert.IsNotNull(loaded);
        Assert.AreEqual(MemberId, loaded.MemberId);
        Assert.AreEqual(ClassId, loaded.ClassId);
        Assert.AreEqual("Spinning", loaded.ClassName);
        Assert.AreEqual(Now.AddHours(5), loaded.ClassStart);
        Assert.AreEqual(BookingStatus.Active, loaded.Status);
        Assert.IsNull(loaded.CancellationReason);
    }

    [TestMethod]
    public async Task GetById_InvalidId_ReturnsNull()
    {
        var repo = await NewRepositoryAsync();

        Assert.IsNull(await repo.GetByIdAsync("ikke-et-gyldigt-id"));
    }

    [TestMethod]
    public async Task Update_CancelledBooking_IsSavedWithReason()
    {
        var repo = await NewRepositoryAsync();
        var booking = NewBooking();
        await repo.TryInsertAsync(booking);

        booking.Cancel(CancellationReason.MemberCancelled, Now);
        await repo.UpdateAsync(booking);

        var loaded = await repo.GetByIdAsync(booking.Id);
        Assert.AreEqual(BookingStatus.Cancelled, loaded!.Status);
        Assert.AreEqual(CancellationReason.MemberCancelled, loaded.CancellationReason);
        Assert.AreEqual(Now, loaded.CancelledAt);
    }

    [TestMethod]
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

        Assert.AreEqual(1, activeOnly.Count());
        Assert.AreEqual("class-a", activeOnly[0].ClassId);
        Assert.AreEqual(2, all.Count);
    }

    [TestMethod]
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

        Assert.AreEqual(1, activeOnClassA.Count());
        Assert.AreEqual("member-1", activeOnClassA[0].MemberId);
        Assert.AreEqual(2, allOnClassA.Count);
    }

    // ---------------------------------------------------------------- BR05: dobbeltbooking

    [TestMethod]
    public async Task Insert_SecondActiveBookingSameMemberAndClass_IsRejected() // BR05
    {
        var repo = await NewRepositoryAsync();

        Assert.IsTrue(await repo.TryInsertAsync(NewBooking()));
        Assert.IsFalse(await repo.TryInsertAsync(NewBooking())); // det unikke index afviser den
    }

    [TestMethod]
    public async Task Insert_AfterCancellation_SameMemberCanBookAgain() // BR05 edge case
    {
        var repo = await NewRepositoryAsync();
        var first = NewBooking();
        await repo.TryInsertAsync(first);
        first.Cancel(CancellationReason.MemberCancelled, Now);
        await repo.UpdateAsync(first);

        // Indexet gælder kun aktive bookinger (partial index)
        Assert.IsTrue(await repo.TryInsertAsync(NewBooking()));
    }

    // ---------------------------------------------------------------- BR04/BR10: pladser

    [TestMethod]
    public async Task ReserveSeat_UpToCapacity_ThenRejects() // BR04
    {
        var repo = await NewRepositoryAsync();

        Assert.IsTrue(await repo.TryReserveSeatAsync(ClassId, capacity: 2));
        Assert.IsTrue(await repo.TryReserveSeatAsync(ClassId, capacity: 2));
        Assert.IsFalse(await repo.TryReserveSeatAsync(ClassId, capacity: 2));
        Assert.AreEqual(2, await repo.GetBookedCountAsync(ClassId));
    }

    [TestMethod]
    public async Task ReserveSeat_ManyConcurrentRequests_NeverExceedsCapacity() // BR10
    {
        var repo = await NewRepositoryAsync();
        const int capacity = 5;

        // 50 samtidige forsøg på at tage en af 5 pladser
        var attempts = Enumerable.Range(0, 50)
            .Select(_ => repo.TryReserveSeatAsync(ClassId, capacity));
        var results = await Task.WhenAll(attempts);

        Assert.AreEqual(capacity, results.Count(reserved => reserved));
        Assert.AreEqual(capacity, await repo.GetBookedCountAsync(ClassId));
    }

    [TestMethod]
    public async Task ReleaseSeat_DecrementsButNeverBelowZero() // BR11
    {
        var repo = await NewRepositoryAsync();
        await repo.TryReserveSeatAsync(ClassId, capacity: 10);

        await repo.ReleaseSeatAsync(ClassId);
        await repo.ReleaseSeatAsync(ClassId); // én frigivelse for meget

        Assert.AreEqual(0, await repo.GetBookedCountAsync(ClassId));
    }

    [TestMethod]
    public async Task GetBookedCount_UnknownClass_IsZero()
    {
        var repo = await NewRepositoryAsync();

        Assert.AreEqual(0, await repo.GetBookedCountAsync("ukendt-hold"));
    }
}
