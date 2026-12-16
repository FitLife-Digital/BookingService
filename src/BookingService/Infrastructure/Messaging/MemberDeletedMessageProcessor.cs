using System.Text.Json;
using System.Text.RegularExpressions;
using BookingService.Application;

namespace BookingService.Infrastructure.Messaging;

/// <summary>Hvad der skal ske med beskeden i RabbitMQ bagefter.</summary>
public enum MessageOutcome
{
    /// <summary>Behandlet: fjern beskeden fra køen.</summary>
    Ack,

    /// <summary>Ugyldig besked (poison message): fjern den, for den bliver aldrig gyldig.</summary>
    Reject,

    /// <summary>Midlertidig fejl, fx database nede: læg beskeden tilbage i køen og prøv igen.</summary>
    Retry
}

/// <summary>
/// Læser og validerer en MemberDeleted-besked og kalder MemberDeletedHandler.
/// Ligger adskilt fra selve RabbitMQ-lytteren, så logikken kan unit-testes uden RabbitMQ.
/// </summary>
public partial class MemberDeletedMessageProcessor
{
    private static readonly JsonSerializerOptions JsonOptions = new() { PropertyNameCaseInsensitive = true };

    private readonly IMemberDeletedHandler _handler;
    private readonly ILogger<MemberDeletedMessageProcessor> _logger;

    public MemberDeletedMessageProcessor(IMemberDeletedHandler handler, ILogger<MemberDeletedMessageProcessor> logger)
    {
        _handler = handler;
        _logger = logger;
    }

    public async Task<MessageOutcome> ProcessAsync(ReadOnlyMemory<byte> body, CancellationToken ct = default)
    {
        MemberDeletedEvent? memberDeleted;
        try
        {
            memberDeleted = JsonSerializer.Deserialize<MemberDeletedEvent>(body.Span, JsonOptions);
        }
        catch (JsonException ex)
        {
            _logger.LogWarning(ex, "MemberDeleted-besked er ikke gyldig JSON og afvises.");
            return MessageOutcome.Reject;
        }

        var error = Validate(memberDeleted);
        if (error is not null)
        {
            _logger.LogWarning("MemberDeleted-besked afvises: {Error}. EventId: {EventId}", error, memberDeleted?.EventId);
            return MessageOutcome.Reject;
        }

        var memberId = memberDeleted!.Data!.MemberId!;
        try
        {
            var cancelled = await _handler.HandleAsync(memberId, ct);
            _logger.LogInformation(
                "MemberDeleted behandlet for medlem {MemberId}: {Cancelled} booking(er) annulleret. EventId: {EventId}",
                memberId, cancelled, memberDeleted.EventId);
            return MessageOutcome.Ack;
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            _logger.LogError(ex, "Fejl ved behandling af MemberDeleted for medlem {MemberId}. Prøves igen.", memberId);
            return MessageOutcome.Retry;
        }
    }

    /// <summary>Tjekker beskeden mod de vigtigste regler i member-deleted.v1.schema.json.</summary>
    /// <returns>En fejlbesked, eller null hvis beskeden er gyldig.</returns>
    public static string? Validate(MemberDeletedEvent? memberDeleted)
    {
        if (memberDeleted is null)
            return "beskeden er tom";
        if (memberDeleted.EventType != "MemberDeleted")
            return $"forkert eventType '{memberDeleted.EventType}'";
        if (memberDeleted.EventVersion is null || !memberDeleted.EventVersion.StartsWith("1."))
            return $"ukendt eventVersion '{memberDeleted.EventVersion}' (kun 1.x understøttes)";
        if (memberDeleted.Data is null)
            return "data mangler";
        if (memberDeleted.Data.MemberId is null || !ObjectIdPattern().IsMatch(memberDeleted.Data.MemberId))
            return "data.memberId mangler eller er ikke et gyldigt id";

        return null;
    }

    [GeneratedRegex("^[a-f0-9]{24}$")]
    private static partial Regex ObjectIdPattern();
}
