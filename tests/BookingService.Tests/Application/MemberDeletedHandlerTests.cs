using BookingService.Application;
using BookingService.Domain;
using Moq;

namespace BookingService.Tests.Application;

/// <summary>Unit tests af håndteringen af MemberDeleted (BR11, ADR 003).</summary>
[TestClass]
public class MemberDeletedHandlerTests
{
    private const string MemberId = "member-1";
    private const string ClassId = "class-1";
    private static readonly DateTimeOffset Now = new(2026, 12, 10, 12, 0, 0, TimeSpan.Zero);

    private readonly Mock<IBookingRepository> _repo = new();
    private readonly MemberDeletedHandler _sut;

    public MemberDeletedHandlerTests()
    {
        _sut = new MemberDeletedHandler(_repo.Object, new FixedTimeProvider(Now));
    }

    private static Booking ExistingBooking(TimeSpan classStartsIn) =>
        Booking.Create(MemberId, ClassId, "Spinning", Now + classStartsIn, Now.AddDays(-1));

    [TestMethod]
    public async Task Handle_CancelsFutureBookingsAndReleasesSeats() // BR11
    {
        var future1 = ExistingBooking(TimeSpan.FromHours(2));
        var future2 = ExistingBooking(TimeSpan.FromDays(1));
        var past = ExistingBooking(TimeSpan.FromHours(-3));
        _repo.Setup(r => r.GetByMemberAsync(MemberId, BookingStatus.Active, It.IsAny<CancellationToken>()))
            .ReturnsAsync(new List<Booking> { future1, future2, past });

        var cancelled = await _sut.HandleAsync(MemberId);

        Assert.AreEqual(2, cancelled);
        Assert.AreEqual(CancellationReason.MemberDeleted, future1.CancellationReason);
        Assert.AreEqual(CancellationReason.MemberDeleted, future2.CancellationReason);
        Assert.IsTrue(past.IsActive); // historik bevares
        _repo.Verify(r => r.UpdateAsync(It.IsAny<Booking>(), It.IsAny<CancellationToken>()), Times.Exactly(2));
        _repo.Verify(r => r.ReleaseSeatAsync(ClassId, It.IsAny<CancellationToken>()), Times.Exactly(2));
    }

    [TestMethod]
    public async Task Handle_NoBookings_DoesNothing() // idempotens: samme event modtaget to gange
    {
        _repo.Setup(r => r.GetByMemberAsync(MemberId, BookingStatus.Active, It.IsAny<CancellationToken>()))
            .ReturnsAsync(new List<Booking>());

        var cancelled = await _sut.HandleAsync(MemberId);

        Assert.AreEqual(0, cancelled);
        _repo.Verify(r => r.UpdateAsync(It.IsAny<Booking>(), It.IsAny<CancellationToken>()), Times.Never);
        _repo.Verify(r => r.ReleaseSeatAsync(It.IsAny<string>(), It.IsAny<CancellationToken>()), Times.Never);
    }

    [TestMethod]
    public async Task Handle_ClassStartingExactlyNow_IsKeptAsHistory() // edge case
    {
        var startsNow = ExistingBooking(TimeSpan.Zero);
        _repo.Setup(r => r.GetByMemberAsync(MemberId, BookingStatus.Active, It.IsAny<CancellationToken>()))
            .ReturnsAsync(new List<Booking> { startsNow });

        var cancelled = await _sut.HandleAsync(MemberId);

        Assert.AreEqual(0, cancelled);
        Assert.IsTrue(startsNow.IsActive);
    }
}
