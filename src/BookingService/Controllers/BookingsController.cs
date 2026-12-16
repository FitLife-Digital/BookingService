using BookingService.Application;
using BookingService.Domain;
using BookingService.Dtos;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;

namespace BookingService.Controllers;

/// <summary>
/// REST-API for bookinger, jf. fitlife-docs/contracts/openapi/booking-service.yaml.
/// Controlleren indeholder ingen forretningsregler: den læser tokenet, kalder BookingManager
/// og oversætter fejlkoder til HTTP-statuskoder.
/// </summary>
[ApiController]
[Authorize] // BR01: kun indloggede brugere
[Route("api/bookings")]
public class BookingsController : ControllerBase
{
    /// <summary>Claim i JWT med medlemmets id i MemberService (jf. AuthService-kontrakten).</summary>
    public const string MemberIdClaim = "memberId";

    private readonly IBookingManager _bookingManager;
    private readonly ILogger<BookingsController> _logger;

    public BookingsController(
        IBookingManager bookingManager,
        ILogger<BookingsController> logger)
    {
        _bookingManager = bookingManager;
        _logger = logger;
    }

    /// <summary>Book en plads på et hold (Member).</summary>
    [HttpPost]
    [Authorize(Roles = "Member")]
    public async Task<ActionResult<BookingResponse>> Create(CreateBookingRequest request)
    {
        // memberId tages fra tokenet, så et medlem ikke kan booke på vegne af andre
        var memberId = GetMemberId();
        if (memberId is null)
            return MissingMemberId();

        try
        {
            var booking = await _bookingManager.CreateBookingAsync(memberId, request.ClassId);

            _logger.LogInformation("Booking created successfully");

            return CreatedAtAction(nameof(GetById), new { bookingId = booking.Id }, BookingResponse.From(booking));
        }
        catch (BookingRuleException ex)
        {
            return ToProblem(ex);
        }
    }

    /// <summary>Mine bookinger (Member). Standard er aktive bookinger.</summary>
    [HttpGet("me")]
    [Authorize(Roles = "Member")]
    public async Task<ActionResult<List<BookingResponse>>> GetMine([FromQuery] BookingStatus? status)
    {
        var memberId = GetMemberId();
        if (memberId is null)
            return MissingMemberId();

        var bookings = await _bookingManager.GetMyBookingsAsync(memberId, status ?? BookingStatus.Active);
        return Ok(bookings.Select(BookingResponse.From).ToList());
    }

    /// <summary>Deltagerliste for et hold (Trainer, Admin).</summary>
    [HttpGet]
    [Authorize(Roles = "Trainer,Admin")]
    public async Task<ActionResult<List<BookingResponse>>> GetForClass(
        [FromQuery] string classId, [FromQuery] BookingStatus? status)
    {
        if (string.IsNullOrWhiteSpace(classId))
            return ValidationError("classId er påkrævet.");

        var bookings = await _bookingManager.GetBookingsForClassAsync(classId, status);
        return Ok(bookings.Select(BookingResponse.From).ToList());
    }

    /// <summary>Hent én booking (ejeren, Trainer eller Admin).</summary>
    [HttpGet("{bookingId}")]
    public async Task<ActionResult<BookingResponse>> GetById(string bookingId)
    {
        var canSeeAll = User.IsInRole("Trainer") || User.IsInRole("Admin");

        try
        {
            var booking = await _bookingManager.GetBookingAsync(bookingId, GetMemberId() ?? string.Empty, canSeeAll);
            return Ok(BookingResponse.From(booking));
        }
        catch (BookingRuleException ex)
        {
            return ToProblem(ex);
        }
    }

    /// <summary>Afmeld en booking (ejeren eller Admin). BR06, BR11.</summary>
    [HttpPost("{bookingId}/cancel")]
    public async Task<ActionResult<BookingResponse>> Cancel(string bookingId)
    {
        var isAdmin = User.IsInRole("Admin");

        try
        {
            var booking = await _bookingManager.CancelBookingAsync(bookingId, GetMemberId() ?? string.Empty, isAdmin);

            _logger.LogInformation("Booking cancelled successfully");

            return Ok(BookingResponse.From(booking));
        }
        catch (BookingRuleException ex)
        {
            return ToProblem(ex);
        }
    }

    /// <summary>Ledige pladser på et hold (alle roller).</summary>
    [HttpGet("classes/{classId}/availability")]
    public async Task<ActionResult<AvailabilityResponse>> GetAvailability(string classId)
    {
        try
        {
            var availability = await _bookingManager.GetAvailabilityAsync(classId);
            return Ok(AvailabilityResponse.From(availability));
        }
        catch (BookingRuleException ex)
        {
            return ToProblem(ex);
        }
    }

    // ------------------------------------------------------------------ Hjælpemetoder

    private string? GetMemberId()
    {
        var value = User.FindFirst(MemberIdClaim)?.Value;
        return string.IsNullOrWhiteSpace(value) ? null : value;
    }

    /// <summary>Oversætter en fejlkode fra domænet til HTTP-status og ProblemDetails (jf. kontrakten).</summary>
    public static (int Status, string Code, string Title) MapError(BookingErrorCode code) => code switch
    {
        BookingErrorCode.MembershipInactive => (StatusCodes.Status403Forbidden, "MEMBERSHIP_INACTIVE", "Dit medlemskab er ikke aktivt"),
        BookingErrorCode.ClassNotFound => (StatusCodes.Status404NotFound, "CLASS_NOT_FOUND", "Holdet findes ikke"),
        BookingErrorCode.ClassFull => (StatusCodes.Status409Conflict, "CLASS_FULL", "Holdet er fuldt booket"),
        BookingErrorCode.AlreadyBooked => (StatusCodes.Status409Conflict, "ALREADY_BOOKED", "Du har allerede booket dette hold"),
        BookingErrorCode.ClassStarted => (StatusCodes.Status409Conflict, "CLASS_STARTED", "Holdet er allerede startet"),
        BookingErrorCode.AlreadyCancelled => (StatusCodes.Status409Conflict, "ALREADY_CANCELLED", "Bookingen er allerede annulleret"),
        BookingErrorCode.BookingNotFound => (StatusCodes.Status404NotFound, "BOOKING_NOT_FOUND", "Bookingen findes ikke"),
        BookingErrorCode.NotYourBooking => (StatusCodes.Status403Forbidden, "NOT_YOUR_BOOKING", "Det er ikke din booking"),
        _ => (StatusCodes.Status400BadRequest, "BOOKING_RULE_VIOLATION", "Bookingen kunne ikke gennemføres")
    };

    private ObjectResult ToProblem(BookingRuleException ex)
    {
        var (status, code, title) = MapError(ex.Code);

        _logger.LogWarning("Booking rule violation: {Code}", code);

        var problem = new ProblemDetails
        {
            Type = $"https://fitlife.dk/errors/{code.ToLowerInvariant().Replace('_', '-')}",
            Title = title,
            Status = status,
            Detail = ex.Message
        };
        problem.Extensions["code"] = code;
        return new ObjectResult(problem) { StatusCode = status };
    }

    private ObjectResult MissingMemberId()
    {
        _logger.LogWarning("Token is missing memberId");

        var problem = new ProblemDetails
        {
            Type = "https://fitlife.dk/errors/member-id-missing",
            Title = "Tokenet mangler memberId",
            Status = StatusCodes.Status403Forbidden,
            Detail = $"Tokenet skal indeholde claimet '{MemberIdClaim}' for at kunne booke."
        };
        problem.Extensions["code"] = "MEMBER_ID_MISSING";
        return new ObjectResult(problem) { StatusCode = StatusCodes.Status403Forbidden };
    }

    private ObjectResult ValidationError(string message)
    {
        _logger.LogWarning("Invalid booking request");

        var problem = new ProblemDetails
        {
            Title = "Ugyldig request",
            Status = StatusCodes.Status400BadRequest,
            Detail = message
        };
        return BadRequest(problem);
    }
}