namespace BookingService.Domain;

/// <summary>
/// Fejlkoder fra kontrakten. Hver kode hører til en forretningsregel og
/// oversættes til en HTTP-statuskode i controlleren (trin 3).
/// </summary>
public enum BookingErrorCode
{
    MembershipInactive, // BR02 -> 403
    ClassNotFound,      // BR03 -> 404
    ClassFull,          // BR04, BR10 -> 409
    AlreadyBooked,      // BR05 -> 409
    ClassStarted,       // BR06, BR07 -> 409
    AlreadyCancelled,   // -> 409
    BookingNotFound,    // -> 404
    NotYourBooking      // -> 403
}

/// <summary>Kastes når en booking strider mod en forretningsregel.</summary>
public class BookingRuleException : Exception
{
    public BookingErrorCode Code { get; }

    public BookingRuleException(BookingErrorCode code, string message) : base(message)
    {
        Code = code;
    }
}
