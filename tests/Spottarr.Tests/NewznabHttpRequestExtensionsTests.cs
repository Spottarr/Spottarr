using Microsoft.AspNetCore.Http;
using Spottarr.Web.Helpers;

namespace Spottarr.Tests;

internal sealed class NewznabHttpRequestExtensionsTests
{
    [Test]
    public async Task NzbUriUsesIdParameter()
    {
        var uri = CreateRequest().GetNzbUri(6337).Uri;

        await Assert
            .That(uri.AbsoluteUri)
            .IsEqualTo("https://example.com:8383/newznab/api?t=get&id=6337");
    }

    [Test]
    public async Task DetailsUriUsesIdParameter()
    {
        var uri = CreateRequest().GetDetailsUri(6337).Uri;

        await Assert
            .That(uri.AbsoluteUri)
            .IsEqualTo("https://example.com:8383/newznab/api?t=search&id=6337");
    }

    private static HttpRequest CreateRequest()
    {
        var context = new DefaultHttpContext();
        context.Request.Scheme = "https";
        context.Request.Host = new HostString("example.com", 8383);
        return context.Request;
    }
}
