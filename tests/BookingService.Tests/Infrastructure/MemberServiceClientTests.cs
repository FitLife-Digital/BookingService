using System.Net;
using BookingService.Infrastructure.Http;

namespace BookingService.Tests.Infrastructure;

[TestClass]
public class MemberServiceClientTests
{
    private const string MemberId = "6750c0f1a2b3c4d5e6f70822";

    // Samme form som MemberService' membership-svar (status sendes som tal)
    private static string MembershipJson(bool isActive) => $$"""
        {
          "memberId": "{{MemberId}}",
          "status": {{(isActive ? 0 : 1)}},
          "startDate": "2026-01-01",
          "endDate": null,
          "isActive": {{(isActive ? "true" : "false")}}
        }
        """;

    [TestMethod]
    public async Task GetMembership_Active_ReturnsActive() // BR02
    {
        var handler = new FakeHttpMessageHandler(HttpStatusCode.OK, MembershipJson(isActive: true));
        var client = new MemberServiceClient(handler.CreateClient());

        var result = await client.GetMembershipAsync(MemberId);

        Assert.IsNotNull(result);
        Assert.AreEqual(MemberId, result.MemberId);
        Assert.IsTrue(result.IsActive);
    }

    [TestMethod]
    public async Task GetMembership_Inactive_ReturnsInactive() // BR02
    {
        var handler = new FakeHttpMessageHandler(HttpStatusCode.OK, MembershipJson(isActive: false));
        var client = new MemberServiceClient(handler.CreateClient());

        var result = await client.GetMembershipAsync(MemberId);

        Assert.IsNotNull(result);
        Assert.IsFalse(result.IsActive);
    }

    [TestMethod]
    public async Task GetMembership_CallsContractPath()
    {
        var handler = new FakeHttpMessageHandler(HttpStatusCode.OK, MembershipJson(isActive: true));
        var client = new MemberServiceClient(handler.CreateClient());

        await client.GetMembershipAsync(MemberId);

        Assert.AreEqual(HttpMethod.Get, handler.LastRequest!.Method);
        Assert.AreEqual($"http://service:8080/api/members/{MemberId}/membership",
            handler.LastRequest.RequestUri!.ToString());
    }

    [TestMethod]
    public async Task GetMembership_NotFound_ReturnsNull()
    {
        var handler = new FakeHttpMessageHandler(HttpStatusCode.NotFound);
        var client = new MemberServiceClient(handler.CreateClient());

        Assert.IsNull(await client.GetMembershipAsync(MemberId));
    }

    [TestMethod]
    public async Task GetMembership_ServerError_Throws()
    {
        var handler = new FakeHttpMessageHandler(HttpStatusCode.InternalServerError);
        var client = new MemberServiceClient(handler.CreateClient());

        await Assert.ThrowsExactlyAsync<HttpRequestException>(() => client.GetMembershipAsync(MemberId));
    }
}
