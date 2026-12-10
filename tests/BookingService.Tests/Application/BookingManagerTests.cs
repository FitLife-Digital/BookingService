using BookingService.Application;
using BookingService.Domain;
using Moq;

namespace BookingService.Tests.Application;

/// <summary>
/// Unit tests af forretningsreglerne. MemberService, ClassService og databasen
/// er erstattet af mocks (Moq), så kun logikken i BookingManager bliver testet.
/// </summary>
public class BookingManagerTests
{
    private const string MemberId = "member-1";
    private const string OtherMemberId = "member-2";
    private const string ClassId = "class-1";
    private static readonly DateTimeOffset Now = new(2026, 12, 10, 12, 0, 0, TimeSpan.Zero);

    private readonly Mock<IBookingRepository> _repo = new();
    private readonly Mock<IMemberClient> _members = new();
    private readonly Mock<IClassClient> _classes = new();
    private readonly BookingManager _sut;

    public BookingManagerTests()
    {
        _sut = new BookingManager(_repo.Object, _members.Object, _classes.Object, new FixedTimeProvider(Now));

        // "Happy path": aktivt medlem, hold om en time med 20 pladser, ingen eksisterende booking,
        // ledig plads og insert lykkes. Hver test ændrer kun det, den tester.
        _members.Setup(m => m.GetMembershipAsync(MemberId, It.IsAny<CancellationToken>()))
            .ReturnsAsync(new MembershipInfo(MemberId, IsActive: true));
        _classes.Setup(c => c.GetClassAsync(ClassId, It.IsAny<CancellationToken>()))
            .ReturnsAsync(ClassStartingIn(TimeSpan.FromHours(1)));
        _repo.Setup(r => r.GetActiveAsync(MemberId, ClassId, It.IsAny<CancellationToken>()))
            .ReturnsAsync((Booking?)null);
        _repo.Setup(r => r.TryReserveSeatAsync(ClassId, 20, It.IsAny<CancellationToken>()))
            .ReturnsAsync(true);
        _repo.Setup(r => r.TryInsertAsync(It.IsAny<Booking>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(true);
    }

    private static ClassInfo ClassStartingIn(TimeSpan offset, int capacity = 20) =>
        new(ClassId, "Spinning", Now + offset, Now + offset + TimeSpan.FromMinutes(45), capacity);

    private static Booking ExistingBooking(string memberId, TimeSpan classStartsIn) =>
        Booking.Create(memberId, ClassId, "Spinning", Now + classStartsIn, Now.AddDays(-1));

    // ---------------------------------------------------------------- Opret booking

    [Fact]
    public async Task CreateBooking_ValidRequest_ReturnsActiveBooking()
    {
        var booking = await _sut.CreateBookingAsync(MemberId, ClassId);

        Assert.Equal(MemberId, booking.MemberId);
        Assert.Equal(ClassId, booking.ClassId);
        Assert.Equal("Spinning", booking.ClassName);
        Assert.Equal(BookingStatus.Active, booking.Status);
        _repo.Verify(r => r.TryReserveSeatAsync(ClassId, 20, It.IsAny<CancellationToken>()), Times.Once);
        _repo.Verify(r => r.TryInsertAsync(booking, It.IsAny<CancellationToken>()), Times.Once);
    }

    [Fact]
    public async Task CreateBooking_MembershipInactive_ThrowsMembershipInactive() // BR02
    {
        _members.Setup(m => m.GetMembershipAsync(MemberId, It.IsAny<CancellationToken>()))
            .ReturnsAsync(new MembershipInfo(MemberId, IsActive: false));

        var ex = await Assert.ThrowsAsync<BookingRuleException>(() => _sut.CreateBookingAsync(MemberId, ClassId));

        Assert.Equal(BookingErrorCode.MembershipInactive, ex.Code);
        _repo.Verify(r => r.TryReserveSeatAsync(It.IsAny<string>(), It.IsAny<int>(), It.IsAny<CancellationToken>()), Times.Never);
    }

    [Fact]
    public async Task CreateBooking_MemberNotFound_ThrowsMembershipInactive() // BR02 edge case
    {
        _members.Setup(m => m.GetMembershipAsync(MemberId, It.IsAny<CancellationToken>()))
            .ReturnsAsync((MembershipInfo?)null);

        var ex = await Assert.ThrowsAsync<BookingRuleException>(() => _sut.CreateBookingAsync(MemberId, ClassId));

        Assert.Equal(BookingErrorCode.MembershipInactive, ex.Code);
    }

    [Fact]
    public async Task CreateBooking_ClassNotFound_ThrowsClassNotFound() // BR03
    {
        _classes.Setup(c => c.GetClassAsync(ClassId, It.IsAny<CancellationToken>()))
            .ReturnsAsync((ClassInfo?)null);

        var ex = await Assert.ThrowsAsync<BookingRuleException>(() => _sut.CreateBookingAsync(MemberId, ClassId));

        Assert.Equal(BookingErrorCode.ClassNotFound, ex.Code);
    }

    [Fact]
    public async Task CreateBooking_ClassAlreadyStarted_ThrowsClassStarted() // BR07
    {
        _classes.Setup(c => c.GetClassAsync(ClassId, It.IsAny<CancellationToken>()))
            .ReturnsAsync(ClassStartingIn(TimeSpan.FromMinutes(-10)));

        var ex = await Assert.ThrowsAsync<BookingRuleException>(() => _sut.CreateBookingAsync(MemberId, ClassId));

        Assert.Equal(BookingErrorCode.ClassStarted, ex.Code);
    }

    [Fact]
    public async Task CreateBooking_ClassStartsExactlyNow_ThrowsClassStarted() // BR07 edge case
    {
        _classes.Setup(c => c.GetClassAsync(ClassId, It.IsAny<CancellationToken>()))
            .ReturnsAsync(ClassStartingIn(TimeSpan.Zero));

        var ex = await Assert.ThrowsAsync<BookingRuleException>(() => _sut.CreateBookingAsync(MemberId, ClassId));

        Assert.Equal(BookingErrorCode.ClassStarted, ex.Code);
    }

    [Fact]
    public async Task CreateBooking_AlreadyBooked_ThrowsAlreadyBooked() // BR05
    {
        _repo.Setup(r => r.GetActiveAsync(MemberId, ClassId, It.IsAny<CancellationToken>()))
            .ReturnsAsync(ExistingBooking(MemberId, TimeSpan.FromHours(1)));

        var ex = await Assert.ThrowsAsync<BookingRuleException>(() => _sut.CreateBookingAsync(MemberId, ClassId));

        Assert.Equal(BookingErrorCode.AlreadyBooked, ex.Code);
        _repo.Verify(r => r.TryReserveSeatAsync(It.IsAny<string>(), It.IsAny<int>(), It.IsAny<CancellationToken>()), Times.Never);
    }

    [Fact]
    public async Task CreateBooking_ClassFull_ThrowsClassFull() // BR04, BR10
    {
        _repo.Setup(r => r.TryReserveSeatAsync(ClassId, 20, It.IsAny<CancellationToken>()))
            .ReturnsAsync(false);

        var ex = await Assert.ThrowsAsync<BookingRuleException>(() => _sut.CreateBookingAsync(MemberId, ClassId));

        Assert.Equal(BookingErrorCode.ClassFull, ex.Code);
        _repo.Verify(r => r.TryInsertAsync(It.IsAny<Booking>(), It.IsAny<CancellationToken>()), Times.Never);
    }

    [Fact]
    public async Task CreateBooking_ConcurrentDuplicate_ReleasesSeatAndThrowsAlreadyBooked() // BR05 + BR10 edge case
    {
        // To requests fra samme medlem når forbi GetActiveAsync samtidig.
        // Den anden rammer det unikke index ved insert.
        _repo.Setup(r => r.TryInsertAsync(It.IsAny<Booking>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(false);

        var ex = await Assert.ThrowsAsync<BookingRuleException>(() => _sut.CreateBookingAsync(MemberId, ClassId));

        Assert.Equal(BookingErrorCode.AlreadyBooked, ex.Code);
        _repo.Verify(r => r.ReleaseSeatAsync(ClassId, It.IsAny<CancellationToken>()), Times.Once);
    }

    // ---------------------------------------------------------------- Afmeld booking

    [Fact]
    public async Task CancelBooking_OwnBookingBeforeStart_CancelsAndReleasesSeat() // BR06, BR11
    {
        var booking = ExistingBooking(MemberId, TimeSpan.FromHours(1));
        _repo.Setup(r => r.GetByIdAsync("b1", It.IsAny<CancellationToken>())).ReturnsAsync(booking);

        var result = await _sut.CancelBookingAsync("b1", MemberId, requesterIsAdmin: false);

        Assert.Equal(BookingStatus.Cancelled, result.Status);
        Assert.Equal(CancellationReason.MemberCancelled, result.CancellationReason);
        _repo.Verify(r => r.UpdateAsync(booking, It.IsAny<CancellationToken>()), Times.Once);
        _repo.Verify(r => r.ReleaseSeatAsync(ClassId, It.IsAny<CancellationToken>()), Times.Once);
    }

    [Fact]
    public async Task CancelBooking_AfterClassStarted_ThrowsAndKeepsSeat() // BR06
    {
        var booking = ExistingBooking(MemberId, TimeSpan.FromMinutes(-5));
        _repo.Setup(r => r.GetByIdAsync("b1", It.IsAny<CancellationToken>())).ReturnsAsync(booking);

        var ex = await Assert.ThrowsAsync<BookingRuleException>(() =>
            _sut.CancelBookingAsync("b1", MemberId, requesterIsAdmin: false));

        Assert.Equal(BookingErrorCode.ClassStarted, ex.Code);
        _repo.Verify(r => r.ReleaseSeatAsync(It.IsAny<string>(), It.IsAny<CancellationToken>()), Times.Never);
    }

    [Fact]
    public async Task CancelBooking_SomeoneElsesBooking_ThrowsNotYourBooking()
    {
        var booking = ExistingBooking(OtherMemberId, TimeSpan.FromHours(1));
        _repo.Setup(r => r.GetByIdAsync("b1", It.IsAny<CancellationToken>())).ReturnsAsync(booking);

        var ex = await Assert.ThrowsAsync<BookingRuleException>(() =>
            _sut.CancelBookingAsync("b1", MemberId, requesterIsAdmin: false));

        Assert.Equal(BookingErrorCode.NotYourBooking, ex.Code);
        Assert.True(booking.IsActive);
    }

    [Fact]
    public async Task CancelBooking_AdminCancelsOthersBooking_ReasonIsAdminCancelled()
    {
        var booking = ExistingBooking(OtherMemberId, TimeSpan.FromHours(1));
        _repo.Setup(r => r.GetByIdAsync("b1", It.IsAny<CancellationToken>())).ReturnsAsync(booking);

        var result = await _sut.CancelBookingAsync("b1", "admin-user", requesterIsAdmin: true);

        Assert.Equal(CancellationReason.AdminCancelled, result.CancellationReason);
    }

    [Fact]
    public async Task CancelBooking_NotFound_ThrowsBookingNotFound()
    {
        _repo.Setup(r => r.GetByIdAsync("missing", It.IsAny<CancellationToken>())).ReturnsAsync((Booking?)null);

        var ex = await Assert.ThrowsAsync<BookingRuleException>(() =>
            _sut.CancelBookingAsync("missing", MemberId, requesterIsAdmin: false));

        Assert.Equal(BookingErrorCode.BookingNotFound, ex.Code);
    }

    // ---------------------------------------------------------------- Ledige pladser

    [Fact]
    public async Task GetAvailability_ReturnsCapacityMinusBooked()
    {
        _repo.Setup(r => r.GetBookedCountAsync(ClassId, It.IsAny<CancellationToken>())).ReturnsAsync(12);

        var availability = await _sut.GetAvailabilityAsync(ClassId);

        Assert.Equal(20, availability.Capacity);
        Assert.Equal(12, availability.BookedCount);
        Assert.Equal(8, availability.AvailableSpots);
    }

    [Fact]
    public async Task GetAvailability_MoreBookedThanCapacity_AvailableIsNeverNegative() // BR10 edge case
    {
        // Kan ske, hvis en admin sænker kapaciteten på et hold, der allerede har bookinger.
        _repo.Setup(r => r.GetBookedCountAsync(ClassId, It.IsAny<CancellationToken>())).ReturnsAsync(25);

        var availability = await _sut.GetAvailabilityAsync(ClassId);

        Assert.Equal(0, availability.AvailableSpots);
    }

    // ---------------------------------------------------------------- Hent booking og deltagerliste

    [Fact]
    public async Task GetBooking_OwnBooking_ReturnsIt()
    {
        var booking = ExistingBooking(MemberId, TimeSpan.FromHours(1));
        _repo.Setup(r => r.GetByIdAsync("b1", It.IsAny<CancellationToken>())).ReturnsAsync(booking);

        var result = await _sut.GetBookingAsync("b1", MemberId, requesterCanSeeAll: false);

        Assert.Same(booking, result);
    }

    [Fact]
    public async Task GetBooking_SomeoneElsesBookingAsMember_ThrowsNotYourBooking()
    {
        var booking = ExistingBooking(OtherMemberId, TimeSpan.FromHours(1));
        _repo.Setup(r => r.GetByIdAsync("b1", It.IsAny<CancellationToken>())).ReturnsAsync(booking);

        var ex = await Assert.ThrowsAsync<BookingRuleException>(() =>
            _sut.GetBookingAsync("b1", MemberId, requesterCanSeeAll: false));

        Assert.Equal(BookingErrorCode.NotYourBooking, ex.Code);
    }

    [Fact]
    public async Task GetBooking_TrainerOrAdmin_CanSeeAnyBooking()
    {
        var booking = ExistingBooking(OtherMemberId, TimeSpan.FromHours(1));
        _repo.Setup(r => r.GetByIdAsync("b1", It.IsAny<CancellationToken>())).ReturnsAsync(booking);

        var result = await _sut.GetBookingAsync("b1", requesterMemberId: "", requesterCanSeeAll: true);

        Assert.Same(booking, result);
    }

    [Fact]
    public async Task GetBooking_NotFound_ThrowsBookingNotFound()
    {
        _repo.Setup(r => r.GetByIdAsync("missing", It.IsAny<CancellationToken>())).ReturnsAsync((Booking?)null);

        var ex = await Assert.ThrowsAsync<BookingRuleException>(() =>
            _sut.GetBookingAsync("missing", MemberId, requesterCanSeeAll: false));

        Assert.Equal(BookingErrorCode.BookingNotFound, ex.Code);
    }

    [Fact]
    public async Task GetBookingsForClass_ReturnsBookingsFromRepository()
    {
        var bookings = new List<Booking> { ExistingBooking(MemberId, TimeSpan.FromHours(1)) };
        _repo.Setup(r => r.GetByClassAsync(ClassId, BookingStatus.Active, It.IsAny<CancellationToken>()))
            .ReturnsAsync(bookings);

        var result = await _sut.GetBookingsForClassAsync(ClassId, BookingStatus.Active);

        Assert.Single(result);
    }

    // ---------------------------------------------------------------- MemberDeleted-event

    [Fact]
    public async Task HandleMemberDeleted_CancelsFutureBookingsAndReleasesSeats() // BR11
    {
        var future1 = ExistingBooking(MemberId, TimeSpan.FromHours(2));
        var future2 = ExistingBooking(MemberId, TimeSpan.FromDays(1));
        var past = ExistingBooking(MemberId, TimeSpan.FromHours(-3));
        _repo.Setup(r => r.GetByMemberAsync(MemberId, BookingStatus.Active, It.IsAny<CancellationToken>()))
            .ReturnsAsync(new List<Booking> { future1, future2, past });

        var cancelled = await _sut.HandleMemberDeletedAsync(MemberId);

        Assert.Equal(2, cancelled);
        Assert.Equal(CancellationReason.MemberDeleted, future1.CancellationReason);
        Assert.Equal(CancellationReason.MemberDeleted, future2.CancellationReason);
        Assert.True(past.IsActive); // historik bevares
        _repo.Verify(r => r.ReleaseSeatAsync(ClassId, It.IsAny<CancellationToken>()), Times.Exactly(2));
    }

    [Fact]
    public async Task HandleMemberDeleted_NoBookings_DoesNothing() // idempotens: samme event modtaget to gange
    {
        _repo.Setup(r => r.GetByMemberAsync(MemberId, BookingStatus.Active, It.IsAny<CancellationToken>()))
            .ReturnsAsync(new List<Booking>());

        var cancelled = await _sut.HandleMemberDeletedAsync(MemberId);

        Assert.Equal(0, cancelled);
        _repo.Verify(r => r.UpdateAsync(It.IsAny<Booking>(), It.IsAny<CancellationToken>()), Times.Never);
    }
}
