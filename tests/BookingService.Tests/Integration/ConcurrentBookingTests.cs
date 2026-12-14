using BookingService.Application;
using BookingService.Domain;
using BookingService.Infrastructure;
using Moq;

namespace BookingService.Tests.Integration;

/// <summary>
/// Hele bookingprocessen (BookingManager) mod en rigtig MongoDB.
/// MemberService og ClassService er stadig mocket, fordi det er databasen, der testes.
/// </summary>
[Collection(MongoDbCollection.Name)]
[Trait("Category", "Integration")]
public class ConcurrentBookingTests
{
    private const string ClassId = "class-1";
    private static readonly DateTimeOffset Now = new(2026, 12, 10, 12, 0, 0, TimeSpan.Zero);

    private readonly MongoDbFixture _fixture;

    public ConcurrentBookingTests(MongoDbFixture fixture) => _fixture = fixture;

    private async Task<(BookingManager Manager, MongoBookingRepository Repository)> CreateAsync(int capacity)
    {
        var repository = new MongoBookingRepository(_fixture.NewDatabase());
        await repository.CreateIndexesAsync();

        var members = new Mock<IMemberClient>();
        members.Setup(m => m.GetMembershipAsync(It.IsAny<string>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync((string id, CancellationToken _) => new MembershipInfo(id, IsActive: true));

        var classes = new Mock<IClassClient>();
        classes.Setup(c => c.GetClassAsync(ClassId, It.IsAny<CancellationToken>()))
            .ReturnsAsync(new ClassInfo(ClassId, "Spinning", Now.AddHours(2), Now.AddHours(3), capacity));

        var manager = new BookingManager(repository, members.Object, classes.Object, new FixedTimeProvider(Now));
        return (manager, repository);
    }

    /// <summary>Prøver at booke, og returnerer true hvis det lykkedes, false ved en forventet regelfejl.</summary>
    private static async Task<bool> TryBook(BookingManager manager, string memberId)
    {
        try
        {
            await manager.CreateBookingAsync(memberId, ClassId);
            return true;
        }
        catch (BookingRuleException ex) when (ex.Code is BookingErrorCode.ClassFull or BookingErrorCode.AlreadyBooked)
        {
            return false;
        }
    }

    [Fact]
    public async Task ThirtyMembersBookTenSeatsAtOnce_ExactlyTenSucceed() // BR04, BR10
    {
        var (manager, repository) = await CreateAsync(capacity: 10);

        var results = await Task.WhenAll(
            Enumerable.Range(1, 30).Select(i => TryBook(manager, $"member-{i}")));

        Assert.Equal(10, results.Count(ok => ok));
        Assert.Equal(10, await repository.GetBookedCountAsync(ClassId));
    }

    [Fact]
    public async Task SameMemberBooksFiveTimesAtOnce_OnlyOneBookingAndOneSeat() // BR05
    {
        var (manager, repository) = await CreateAsync(capacity: 10);

        var results = await Task.WhenAll(
            Enumerable.Range(1, 5).Select(_ => TryBook(manager, "member-1")));

        Assert.Equal(1, results.Count(ok => ok));
        Assert.Single(await repository.GetByMemberAsync("member-1", BookingStatus.Active));
        // De afviste forsøg skal have givet deres reserverede plads tilbage
        Assert.Equal(1, await repository.GetBookedCountAsync(ClassId));
    }

    [Fact]
    public async Task CancelBooking_ReleasesSeatForAnotherMember() // BR06, BR11
    {
        var (manager, repository) = await CreateAsync(capacity: 1);
        var booking = await manager.CreateBookingAsync("member-1", ClassId);
        Assert.False(await TryBook(manager, "member-2")); // holdet er fuldt

        await manager.CancelBookingAsync(booking.Id, "member-1", requesterIsAdmin: false);

        Assert.True(await TryBook(manager, "member-2"));
        Assert.Equal(1, await repository.GetBookedCountAsync(ClassId));
    }
}
