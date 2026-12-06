using BookingService.Domain;

namespace BookingService.Tests.Domain;

public class BookingTests
{
    private static readonly DateTimeOffset Now = new(2026, 12, 10, 12, 0, 0, TimeSpan.Zero);

    private static Booking NewBooking(DateTimeOffset classStart) =>
        Booking.Create("member-1", "class-1", "Spinning", classStart, Now);

    [Fact]
    public void Create_ValidInput_IsActiveWithoutCancellation()
    {
        var booking = NewBooking(Now.AddHours(5));

        Assert.Equal(BookingStatus.Active, booking.Status);
        Assert.True(booking.IsActive);
        Assert.Null(booking.CancellationReason);
        Assert.Null(booking.CancelledAt);
        Assert.Equal(Now, booking.CreatedAt);
    }

    [Theory]
    [InlineData("")]
    [InlineData("   ")]
    public void Create_MissingMemberId_Throws(string memberId)
    {
        Assert.Throws<ArgumentException>(() =>
            Booking.Create(memberId, "class-1", "Spinning", Now.AddHours(1), Now));
    }

    [Fact]
    public void Cancel_BeforeClassStarts_SetsCancelled() // BR06
    {
        var booking = NewBooking(Now.AddHours(1));

        booking.Cancel(CancellationReason.MemberCancelled, Now);

        Assert.Equal(BookingStatus.Cancelled, booking.Status);
        Assert.Equal(CancellationReason.MemberCancelled, booking.CancellationReason);
        Assert.Equal(Now, booking.CancelledAt);
    }

    [Fact]
    public void Cancel_AfterClassStarted_ThrowsClassStarted() // BR06
    {
        var booking = NewBooking(Now.AddMinutes(-1));

        var ex = Assert.Throws<BookingRuleException>(() =>
            booking.Cancel(CancellationReason.MemberCancelled, Now));

        Assert.Equal(BookingErrorCode.ClassStarted, ex.Code);
        Assert.True(booking.IsActive);
    }

    [Fact]
    public void Cancel_ExactlyAtClassStart_ThrowsClassStarted() // BR06 edge case
    {
        var booking = NewBooking(Now);

        var ex = Assert.Throws<BookingRuleException>(() =>
            booking.Cancel(CancellationReason.MemberCancelled, Now));

        Assert.Equal(BookingErrorCode.ClassStarted, ex.Code);
    }

    [Fact]
    public void Cancel_Twice_ThrowsAlreadyCancelled()
    {
        var booking = NewBooking(Now.AddHours(1));
        booking.Cancel(CancellationReason.MemberCancelled, Now);

        var ex = Assert.Throws<BookingRuleException>(() =>
            booking.Cancel(CancellationReason.MemberCancelled, Now));

        Assert.Equal(BookingErrorCode.AlreadyCancelled, ex.Code);
    }

    [Fact]
    public void Cancel_MemberDeletedAfterClassStarted_IsAllowed()
    {
        var booking = NewBooking(Now.AddHours(-1));

        booking.Cancel(CancellationReason.MemberDeleted, Now);

        Assert.Equal(CancellationReason.MemberDeleted, booking.CancellationReason);
    }
}
