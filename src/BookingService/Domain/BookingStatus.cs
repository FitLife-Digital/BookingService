namespace BookingService.Domain;

/// <summary>Status på en booking (jf. kontrakten booking-service.yaml).</summary>
public enum BookingStatus
{
    Active,
    Cancelled
}

/// <summary>Hvorfor en booking blev annulleret.</summary>
public enum CancellationReason
{
    MemberCancelled,
    AdminCancelled,
    MemberDeleted
}
