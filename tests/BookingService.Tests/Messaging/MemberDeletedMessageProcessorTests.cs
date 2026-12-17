using System.Text;
using System.Text.Json;
using BookingService.Application;
using BookingService.Infrastructure.Messaging;
using Microsoft.Extensions.Logging.Abstractions;
using Moq;

namespace BookingService.Tests.Messaging;

/// <summary>
/// Unit tests af læsning og validering af MemberDeleted-beskeder (uden RabbitMQ).
/// Beskederne bygges i samme format, som MemberService sender (camelCase JSON).
/// </summary>
[TestClass]
public class MemberDeletedMessageProcessorTests
{
    private const string ValidMemberId = "6750c0f1a2b3c4d5e6f70822";

    private readonly Mock<IMemberDeletedHandler> _handler = new();
    private readonly MemberDeletedMessageProcessor _sut;

    public MemberDeletedMessageProcessorTests()
    {
        _sut = new MemberDeletedMessageProcessor(_handler.Object, NullLogger<MemberDeletedMessageProcessor>.Instance);
    }

    /// <summary>Bygger en besked som MemberService. Hvert felt kan overskrives for at lave ugyldige beskeder.</summary>
    private static byte[] Message(
        string? eventType = "MemberDeleted",
        string? eventVersion = "1.0.0",
        string? memberId = ValidMemberId,
        bool includeData = true)
    {
        var message = new Dictionary<string, object?>
        {
            ["eventId"] = Guid.NewGuid(),
            ["eventType"] = eventType,
            ["eventVersion"] = eventVersion,
            ["occurredAt"] = DateTime.UtcNow,
            ["source"] = "MemberService",
            ["correlationId"] = "0HN8K2J4L5M6N",
        };
        if (includeData)
            message["data"] = new Dictionary<string, object?> { ["memberId"] = memberId, ["deletedBy"] = "admin-1" };

        return JsonSerializer.SerializeToUtf8Bytes(message);
    }

    [TestMethod]
    public async Task ValidMessage_CallsHandlerAndAcks() // BR11
    {
        _handler.Setup(h => h.HandleAsync(ValidMemberId, It.IsAny<CancellationToken>())).ReturnsAsync(2);

        var outcome = await _sut.ProcessAsync(Message());

        Assert.AreEqual(MessageOutcome.Ack, outcome);
        _handler.Verify(h => h.HandleAsync(ValidMemberId, It.IsAny<CancellationToken>()), Times.Once);
    }

    [TestMethod]
    public async Task ExampleFromContract_IsAccepted()
    {
        // Eksemplet fra fitlife-docs/contracts/events/examples/member-deleted.example.json
        var json = """
            {
              "eventId": "3f6c2b1e-8a4d-4c2a-9b7e-1d2f3a4b5c6d",
              "eventType": "MemberDeleted",
              "eventVersion": "1.0.0",
              "occurredAt": "2026-12-10T14:32:05Z",
              "source": "MemberService",
              "correlationId": "0HN8K2J4L5M6N",
              "data": { "memberId": "6750c0f1a2b3c4d5e6f70822", "deletedBy": "6750c0f1a2b3c4d5e6f70811" }
            }
            """;

        var outcome = await _sut.ProcessAsync(Encoding.UTF8.GetBytes(json));

        Assert.AreEqual(MessageOutcome.Ack, outcome);
    }

    [TestMethod]
    [DataRow("ikke json")]
    [DataRow("")]
    [DataRow("null")]
    public async Task InvalidJson_IsRejectedWithoutCallingHandler(string body) // poison message
    {
        var outcome = await _sut.ProcessAsync(Encoding.UTF8.GetBytes(body));

        Assert.AreEqual(MessageOutcome.Reject, outcome);
        _handler.Verify(h => h.HandleAsync(It.IsAny<string>(), It.IsAny<CancellationToken>()), Times.Never);
    }

    [TestMethod]
    public async Task WrongEventType_IsRejected()
    {
        var outcome = await _sut.ProcessAsync(Message(eventType: "MemberCreated"));

        Assert.AreEqual(MessageOutcome.Reject, outcome);
    }

    [TestMethod]
    [DataRow("2.0.0")]
    [DataRow((string?)null)]
    public async Task UnsupportedEventVersion_IsRejected(string? version) // versionering, jf. kontrakten
    {
        var outcome = await _sut.ProcessAsync(Message(eventVersion: version));

        Assert.AreEqual(MessageOutcome.Reject, outcome);
    }

    [TestMethod]
    public async Task NewerMinorVersion_IsAccepted() // 1.1.0 = nye valgfrie felter, stadig kompatibel
    {
        var outcome = await _sut.ProcessAsync(Message(eventVersion: "1.1.0"));

        Assert.AreEqual(MessageOutcome.Ack, outcome);
    }

    [TestMethod]
    public async Task MissingData_IsRejected()
    {
        var outcome = await _sut.ProcessAsync(Message(includeData: false));

        Assert.AreEqual(MessageOutcome.Reject, outcome);
    }

    [TestMethod]
    [DataRow((string?)null)]
    [DataRow("abc")]
    [DataRow("6750C0F1A2B3C4D5E6F70822")] // store bogstaver: ikke et ObjectId-format
    public async Task InvalidMemberId_IsRejected(string? memberId)
    {
        var outcome = await _sut.ProcessAsync(Message(memberId: memberId));

        Assert.AreEqual(MessageOutcome.Reject, outcome);
        _handler.Verify(h => h.HandleAsync(It.IsAny<string>(), It.IsAny<CancellationToken>()), Times.Never);
    }

    [TestMethod]
    public async Task HandlerFails_IsRetried() // midlertidig fejl, fx database nede
    {
        _handler.Setup(h => h.HandleAsync(ValidMemberId, It.IsAny<CancellationToken>()))
            .ThrowsAsync(new TimeoutException("MongoDB svarer ikke"));

        var outcome = await _sut.ProcessAsync(Message());

        Assert.AreEqual(MessageOutcome.Retry, outcome);
    }
}
