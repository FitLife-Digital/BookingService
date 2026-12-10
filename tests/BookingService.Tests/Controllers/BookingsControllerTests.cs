using System.Security.Claims;
using BookingService.Application;
using BookingService.Controllers;
using BookingService.Domain;
using BookingService.Dtos;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Moq;

namespace BookingService.Tests.Controllers;

/// <summary>
/// Unit tests af BookingsController. BookingManager er mocket, så det kun er controllerens
/// eget ansvar, der testes: læse tokenet, kalde manageren og oversætte fejl til HTTP-svar.
/// </summary>
public class BookingsControllerTests
{
    private const string MemberId = "member-1";
    private const string ClassId = "class-1";
    private static readonly DateTimeOffset Now = new(2026, 12, 10, 12, 0, 0, TimeSpan.Zero);

    private readonly Mock<IBookingManager> _manager = new();

    /// <summary>Opretter controlleren med en indlogget bruger med de givne claims.</summary>
    private BookingsController CreateController(string? memberId, params string[] roles)
    {
        var claims = new List<Claim>();
        if (memberId is not null)
            claims.Add(new Claim(BookingsController.MemberIdClaim, memberId));
        claims.AddRange(roles.Select(role => new Claim(ClaimTypes.Role, role)));

        var user = new ClaimsPrincipal(new ClaimsIdentity(claims, authenticationType: "Test"));
        return new BookingsController(_manager.Object)
        {
            ControllerContext = new ControllerContext { HttpContext = new DefaultHttpContext { User = user } }
        };
    }

    private static Booking NewBooking(string memberId = MemberId, string id = "b1")
    {
        var booking = Booking.Create(memberId, ClassId, "Spinning", Now.AddHours(2), Now);
        booking.Id = id;
        return booking;
    }

    private static ProblemDetails AssertProblem(IActionResult? result, int expectedStatus, string expectedCode)
    {
        var objectResult = Assert.IsAssignableFrom<ObjectResult>(result);
        Assert.Equal(expectedStatus, objectResult.StatusCode);
        var problem = Assert.IsType<ProblemDetails>(objectResult.Value);
        Assert.Equal(expectedCode, problem.Extensions["code"]);
        return problem;
    }

    // ---------------------------------------------------------------- Sikkerhed (BR01)

    [Fact]
    public void Controller_RequiresAuthorization() // BR01
    {
        var attributes = typeof(BookingsController).GetCustomAttributes(typeof(AuthorizeAttribute), true);

        Assert.NotEmpty(attributes);
    }

    [Theory]
    [InlineData(nameof(BookingsController.Create), "Member")]
    [InlineData(nameof(BookingsController.GetMine), "Member")]
    [InlineData(nameof(BookingsController.GetForClass), "Trainer,Admin")]
    public void Endpoint_RequiresRole(string methodName, string expectedRoles)
    {
        var method = typeof(BookingsController).GetMethod(methodName)!;
        var authorize = method.GetCustomAttributes(typeof(AuthorizeAttribute), true)
            .Cast<AuthorizeAttribute>()
            .Single();

        Assert.Equal(expectedRoles, authorize.Roles);
    }

    // ---------------------------------------------------------------- POST /api/bookings

    [Fact]
    public async Task Create_Success_Returns201WithBooking()
    {
        _manager.Setup(m => m.CreateBookingAsync(MemberId, ClassId, It.IsAny<CancellationToken>()))
            .ReturnsAsync(NewBooking());
        var controller = CreateController(MemberId, "Member");

        var result = await controller.Create(new CreateBookingRequest(ClassId));

        var created = Assert.IsType<CreatedAtActionResult>(result.Result);
        Assert.Equal(nameof(BookingsController.GetById), created.ActionName);
        var body = Assert.IsType<BookingResponse>(created.Value);
        Assert.Equal("b1", body.Id);
        Assert.Equal("Active", body.Status);
    }

    [Fact]
    public async Task Create_UsesMemberIdFromToken() // BR01: man kan ikke booke for andre
    {
        _manager.Setup(m => m.CreateBookingAsync(It.IsAny<string>(), ClassId, It.IsAny<CancellationToken>()))
            .ReturnsAsync(NewBooking());
        var controller = CreateController("member-from-token", "Member");

        await controller.Create(new CreateBookingRequest(ClassId));

        _manager.Verify(m => m.CreateBookingAsync("member-from-token", ClassId, It.IsAny<CancellationToken>()), Times.Once);
    }

    [Fact]
    public async Task Create_TokenWithoutMemberId_Returns403()
    {
        var controller = CreateController(memberId: null, "Member");

        var result = await controller.Create(new CreateBookingRequest(ClassId));

        AssertProblem(result.Result, StatusCodes.Status403Forbidden, "MEMBER_ID_MISSING");
        _manager.Verify(m => m.CreateBookingAsync(It.IsAny<string>(), It.IsAny<string>(), It.IsAny<CancellationToken>()), Times.Never);
    }

    [Theory]
    [InlineData(BookingErrorCode.MembershipInactive, 403, "MEMBERSHIP_INACTIVE")] // BR02
    [InlineData(BookingErrorCode.ClassNotFound, 404, "CLASS_NOT_FOUND")]         // BR03
    [InlineData(BookingErrorCode.ClassFull, 409, "CLASS_FULL")]                  // BR04, BR10
    [InlineData(BookingErrorCode.AlreadyBooked, 409, "ALREADY_BOOKED")]          // BR05
    [InlineData(BookingErrorCode.ClassStarted, 409, "CLASS_STARTED")]            // BR07
    public async Task Create_BusinessRuleViolation_ReturnsProblemWithCode(
        BookingErrorCode errorCode, int expectedStatus, string expectedCode)
    {
        _manager.Setup(m => m.CreateBookingAsync(MemberId, ClassId, It.IsAny<CancellationToken>()))
            .ThrowsAsync(new BookingRuleException(errorCode, "fejl"));
        var controller = CreateController(MemberId, "Member");

        var result = await controller.Create(new CreateBookingRequest(ClassId));

        AssertProblem(result.Result, expectedStatus, expectedCode);
    }

    // ---------------------------------------------------------------- GET /api/bookings/me

    [Fact]
    public async Task GetMine_ReturnsActiveBookingsByDefault()
    {
        _manager.Setup(m => m.GetMyBookingsAsync(MemberId, BookingStatus.Active, It.IsAny<CancellationToken>()))
            .ReturnsAsync(new List<Booking> { NewBooking("member-1", "b1"), NewBooking("member-1", "b2") });
        var controller = CreateController(MemberId, "Member");

        var result = await controller.GetMine(status: null);

        var ok = Assert.IsType<OkObjectResult>(result.Result);
        var body = Assert.IsType<List<BookingResponse>>(ok.Value);
        Assert.Equal(2, body.Count);
    }

    // ---------------------------------------------------------------- GET /api/bookings?classId=

    [Fact]
    public async Task GetForClass_ReturnsParticipants()
    {
        _manager.Setup(m => m.GetBookingsForClassAsync(ClassId, null, It.IsAny<CancellationToken>()))
            .ReturnsAsync(new List<Booking> { NewBooking() });
        var controller = CreateController(memberId: null, "Trainer");

        var result = await controller.GetForClass(ClassId, status: null);

        var ok = Assert.IsType<OkObjectResult>(result.Result);
        Assert.Single(Assert.IsType<List<BookingResponse>>(ok.Value));
    }

    // ---------------------------------------------------------------- GET /api/bookings/{id}

    [Fact]
    public async Task GetById_AsMember_PassesMemberIdAndCannotSeeAll()
    {
        _manager.Setup(m => m.GetBookingAsync("b1", MemberId, false, It.IsAny<CancellationToken>()))
            .ReturnsAsync(NewBooking());
        var controller = CreateController(MemberId, "Member");

        var result = await controller.GetById("b1");

        Assert.IsType<OkObjectResult>(result.Result);
    }

    [Theory]
    [InlineData("Trainer")]
    [InlineData("Admin")]
    public async Task GetById_AsTrainerOrAdmin_CanSeeAll(string role)
    {
        _manager.Setup(m => m.GetBookingAsync("b1", It.IsAny<string>(), true, It.IsAny<CancellationToken>()))
            .ReturnsAsync(NewBooking());
        var controller = CreateController(memberId: null, role);

        var result = await controller.GetById("b1");

        Assert.IsType<OkObjectResult>(result.Result);
    }

    [Fact]
    public async Task GetById_SomeoneElsesBooking_Returns403()
    {
        _manager.Setup(m => m.GetBookingAsync("b1", MemberId, false, It.IsAny<CancellationToken>()))
            .ThrowsAsync(new BookingRuleException(BookingErrorCode.NotYourBooking, "fejl"));
        var controller = CreateController(MemberId, "Member");

        var result = await controller.GetById("b1");

        AssertProblem(result.Result, StatusCodes.Status403Forbidden, "NOT_YOUR_BOOKING");
    }

    [Fact]
    public async Task GetById_NotFound_Returns404()
    {
        _manager.Setup(m => m.GetBookingAsync("missing", MemberId, false, It.IsAny<CancellationToken>()))
            .ThrowsAsync(new BookingRuleException(BookingErrorCode.BookingNotFound, "fejl"));
        var controller = CreateController(MemberId, "Member");

        var result = await controller.GetById("missing");

        AssertProblem(result.Result, StatusCodes.Status404NotFound, "BOOKING_NOT_FOUND");
    }

    // ---------------------------------------------------------------- POST /api/bookings/{id}/cancel

    [Fact]
    public async Task Cancel_OwnBooking_Returns200WithCancelledBooking() // BR06, BR11
    {
        var booking = NewBooking();
        booking.Cancel(CancellationReason.MemberCancelled, Now);
        _manager.Setup(m => m.CancelBookingAsync("b1", MemberId, false, It.IsAny<CancellationToken>()))
            .ReturnsAsync(booking);
        var controller = CreateController(MemberId, "Member");

        var result = await controller.Cancel("b1");

        var ok = Assert.IsType<OkObjectResult>(result.Result);
        var body = Assert.IsType<BookingResponse>(ok.Value);
        Assert.Equal("Cancelled", body.Status);
        Assert.Equal("MemberCancelled", body.CancellationReason);
    }

    [Fact]
    public async Task Cancel_AsAdmin_PassesIsAdmin()
    {
        _manager.Setup(m => m.CancelBookingAsync("b1", It.IsAny<string>(), true, It.IsAny<CancellationToken>()))
            .ReturnsAsync(NewBooking());
        var controller = CreateController(memberId: null, "Admin");

        await controller.Cancel("b1");

        _manager.Verify(m => m.CancelBookingAsync("b1", It.IsAny<string>(), true, It.IsAny<CancellationToken>()), Times.Once);
    }

    [Theory]
    [InlineData(BookingErrorCode.ClassStarted, 409, "CLASS_STARTED")]         // BR06
    [InlineData(BookingErrorCode.AlreadyCancelled, 409, "ALREADY_CANCELLED")]
    [InlineData(BookingErrorCode.NotYourBooking, 403, "NOT_YOUR_BOOKING")]
    [InlineData(BookingErrorCode.BookingNotFound, 404, "BOOKING_NOT_FOUND")]
    public async Task Cancel_RuleViolation_ReturnsProblemWithCode(
        BookingErrorCode errorCode, int expectedStatus, string expectedCode)
    {
        _manager.Setup(m => m.CancelBookingAsync("b1", MemberId, false, It.IsAny<CancellationToken>()))
            .ThrowsAsync(new BookingRuleException(errorCode, "fejl"));
        var controller = CreateController(MemberId, "Member");

        var result = await controller.Cancel("b1");

        AssertProblem(result.Result, expectedStatus, expectedCode);
    }

    // ---------------------------------------------------------------- GET /api/bookings/classes/{id}/availability

    [Fact]
    public async Task GetAvailability_Returns200()
    {
        _manager.Setup(m => m.GetAvailabilityAsync(ClassId, It.IsAny<CancellationToken>()))
            .ReturnsAsync(new Availability(ClassId, 20, 12, 8));
        var controller = CreateController(MemberId, "Member");

        var result = await controller.GetAvailability(ClassId);

        var ok = Assert.IsType<OkObjectResult>(result.Result);
        var body = Assert.IsType<AvailabilityResponse>(ok.Value);
        Assert.Equal(8, body.AvailableSpots);
    }

    [Fact]
    public async Task GetAvailability_ClassNotFound_Returns404()
    {
        _manager.Setup(m => m.GetAvailabilityAsync("missing", It.IsAny<CancellationToken>()))
            .ThrowsAsync(new BookingRuleException(BookingErrorCode.ClassNotFound, "fejl"));
        var controller = CreateController(MemberId, "Member");

        var result = await controller.GetAvailability("missing");

        AssertProblem(result.Result, StatusCodes.Status404NotFound, "CLASS_NOT_FOUND");
    }

    // ---------------------------------------------------------------- Fejlkoder

    [Fact]
    public void MapError_EveryErrorCodeHasAContractCode()
    {
        foreach (var code in Enum.GetValues<BookingErrorCode>())
        {
            var (_, contractCode, _) = BookingsController.MapError(code);
            Assert.NotEqual("BOOKING_RULE_VIOLATION", contractCode);
        }
    }
}
