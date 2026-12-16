using BookingService.Domain;

namespace BookingService.Tests.Domain;

[TestClass]
public class BookingTests
{
    private static readonly DateTimeOffset Now = new(2026, 12, 10, 12, 0, 0, TimeSpan.Zero);

    private static Booking NewBooking(DateTimeOffset classStart) =>
        Booking.Create("member-1", "class-1", "Spinning", classStart, Now);

    [TestMethod]
    public void Create_ValidInput_IsActiveWithoutCancellation()
    {
        var booking = NewBooking(Now.AddHours(5));

        Assert.AreEqual(BookingStatus.Active, booking.Status);
        Assert.IsTrue(booking.IsActive);
        Assert.IsNull(booking.CancellationReason);
        Assert.IsNull(booking.CancelledAt);
        Assert.AreEqual(Now, booking.CreatedAt);
    }

    [TestMethod]
    [DataRow("")]
    [DataRow("   ")]
    public void Create_MissingMemberId_Throws(string memberId)
    {
        Assert.ThrowsExactly<ArgumentException>(() =>
            Booking.Create(memberId, "class-1", "Spinning", Now.AddHours(1), Now));
    }

    [TestMethod]
    public void Cancel_BeforeClassStarts_SetsCancelled() // BR06
    {
        var booking = NewBooking(Now.AddHours(1));

        booking.Cancel(CancellationReason.MemberCancelled, Now);

        Assert.AreEqual(BookingStatus.Cancelled, booking.Status);
        Assert.AreEqual(CancellationReason.MemberCancelled, booking.CancellationReason);
        Assert.AreEqual(Now, booking.CancelledAt);
    }

    [TestMethod]
    public void Cancel_AfterClassStarted_ThrowsClassStarted() // BR06
    {
        var booking = NewBooking(Now.AddMinutes(-1));

        var ex = Assert.ThrowsExactly<BookingRuleException>(() =>
            booking.Cancel(CancellationReason.MemberCancelled, Now));

        Assert.AreEqual(BookingErrorCode.ClassStarted, ex.Code);
        Assert.IsTrue(booking.IsActive);
    }

    [TestMethod]
    public void Cancel_ExactlyAtClassStart_ThrowsClassStarted() // BR06 edge case
    {
        var booking = NewBooking(Now);

        var ex = Assert.ThrowsExactly<BookingRuleException>(() =>
            booking.Cancel(CancellationReason.MemberCancelled, Now));

        Assert.AreEqual(BookingErrorCode.ClassStarted, ex.Code);
    }

    [TestMethod]
    public void Cancel_Twice_ThrowsAlreadyCancelled()
    {
        var booking = NewBooking(Now.AddHours(1));
        booking.Cancel(CancellationReason.MemberCancelled, Now);

        var ex = Assert.ThrowsExactly<BookingRuleException>(() =>
            booking.Cancel(CancellationReason.MemberCancelled, Now));

        Assert.AreEqual(BookingErrorCode.AlreadyCancelled, ex.Code);
    }

    [TestMethod]
    public void Cancel_MemberDeletedAfterClassStarted_IsAllowed()
    {
        var booking = NewBooking(Now.AddHours(-1));

        booking.Cancel(CancellationReason.MemberDeleted, Now);

        Assert.AreEqual(CancellationReason.MemberDeleted, booking.CancellationReason);
    }
}
