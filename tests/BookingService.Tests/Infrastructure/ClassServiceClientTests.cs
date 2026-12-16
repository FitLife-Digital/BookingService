using System.Net;
using BookingService.Infrastructure.Http;

namespace BookingService.Tests.Infrastructure;

[TestClass]
public class ClassServiceClientTests
{
    // Samme form som ClassService' FitnessClassResponse
    private const string ClassJson = """
        {
          "id": "6750c0f1a2b3c4d5e6f70901",
          "name": "Spinning",
          "description": null,
          "center": "Aarhus C",
          "room": "Sal 2",
          "trainerName": "Anna",
          "timeSlot": { "start": "2026-12-18T17:00:00+00:00", "end": "2026-12-18T18:00:00+00:00" },
          "capacity": 20,
          "hasStarted": false,
          "createdAt": "2026-12-10T12:00:00Z"
        }
        """;

    [TestMethod]
    public async Task GetClass_Ok_MapsResponseToClassInfo()
    {
        var handler = new FakeHttpMessageHandler(HttpStatusCode.OK, ClassJson);
        var client = new ClassServiceClient(handler.CreateClient());

        var result = await client.GetClassAsync("6750c0f1a2b3c4d5e6f70901");

        Assert.IsNotNull(result);
        Assert.AreEqual("6750c0f1a2b3c4d5e6f70901", result.Id);
        Assert.AreEqual("Spinning", result.Name);
        Assert.AreEqual(new DateTimeOffset(2026, 12, 18, 17, 0, 0, TimeSpan.Zero), result.Start);
        Assert.AreEqual(new DateTimeOffset(2026, 12, 18, 18, 0, 0, TimeSpan.Zero), result.End);
        Assert.AreEqual(20, result.Capacity);
    }

    [TestMethod]
    public async Task GetClass_CallsContractPath()
    {
        var handler = new FakeHttpMessageHandler(HttpStatusCode.OK, ClassJson);
        var client = new ClassServiceClient(handler.CreateClient());

        await client.GetClassAsync("6750c0f1a2b3c4d5e6f70901");

        Assert.AreEqual(HttpMethod.Get, handler.LastRequest!.Method);
        Assert.AreEqual("http://service:8080/api/classes/6750c0f1a2b3c4d5e6f70901",
            handler.LastRequest.RequestUri!.ToString());
    }

    [TestMethod]
    public async Task GetClass_NotFound_ReturnsNull() // BR03
    {
        var handler = new FakeHttpMessageHandler(HttpStatusCode.NotFound);
        var client = new ClassServiceClient(handler.CreateClient());

        Assert.IsNull(await client.GetClassAsync("6750c0f1a2b3c4d5e6f70999"));
    }

    [TestMethod]
    public async Task GetClass_ServerError_Throws()
    {
        var handler = new FakeHttpMessageHandler(HttpStatusCode.InternalServerError);
        var client = new ClassServiceClient(handler.CreateClient());

        await Assert.ThrowsExactlyAsync<HttpRequestException>(() => client.GetClassAsync("6750c0f1a2b3c4d5e6f70901"));
    }
}
