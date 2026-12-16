using System.Net;
using BookingService.Infrastructure.Http;
using Microsoft.AspNetCore.Http;

namespace BookingService.Tests.Infrastructure;

[TestClass]
public class BearerTokenHandlerTests
{
    private static async Task<HttpRequestMessage> SendThroughHandler(HttpContext? httpContext)
    {
        var fake = new FakeHttpMessageHandler(HttpStatusCode.OK);
        var handler = new BearerTokenHandler(new HttpContextAccessor { HttpContext = httpContext })
        {
            InnerHandler = fake
        };

        using var invoker = new HttpMessageInvoker(handler);
        await invoker.SendAsync(new HttpRequestMessage(HttpMethod.Get, "http://service:8080/api/classes/1"), CancellationToken.None);

        return fake.LastRequest!;
    }

    [TestMethod]
    public async Task Send_ForwardsCallersBearerToken()
    {
        var context = new DefaultHttpContext();
        context.Request.Headers.Authorization = "Bearer abc.def.ghi";

        var sent = await SendThroughHandler(context);

        Assert.IsNotNull(sent.Headers.Authorization);
        Assert.AreEqual("Bearer", sent.Headers.Authorization.Scheme);
        Assert.AreEqual("abc.def.ghi", sent.Headers.Authorization.Parameter);
    }

    [TestMethod]
    public async Task Send_WithoutHttpContext_SendsNoToken() // fx et kald uden for et request
    {
        var sent = await SendThroughHandler(httpContext: null);

        Assert.IsNull(sent.Headers.Authorization);
    }
}
