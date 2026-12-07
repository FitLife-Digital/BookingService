namespace BookingService.Tests;

/// <summary>
/// Et "ur", der altid viser samme tidspunkt, så tests om BR06/BR07 ikke afhænger af,
/// hvornår de bliver kørt.
/// </summary>
public class FixedTimeProvider : TimeProvider
{
    private readonly DateTimeOffset _now;

    public FixedTimeProvider(DateTimeOffset now) => _now = now;

    public override DateTimeOffset GetUtcNow() => _now;
}
