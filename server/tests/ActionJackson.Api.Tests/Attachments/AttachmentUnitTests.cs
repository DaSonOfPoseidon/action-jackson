using System.Net;
using ActionJackson.Api.Attachments;
using ActionJackson.Api.Platform;
using ActionJackson.Core.Attachments;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Http.Features;
using Microsoft.Extensions.DependencyInjection;

namespace ActionJackson.Api.Tests.Attachments;

// The pieces of the attachment endpoints that need no database: the body limit, the extra rate limit, the download header.
public class AttachmentUnitTests
{
    private sealed class Limit(bool readOnly = false) : IHttpMaxRequestBodySizeFeature
    {
        public bool IsReadOnly => readOnly;

        public long? MaxRequestBodySize { get; set; } = 30_000_000;
    }

    [Fact]
    public void The_body_limit_is_raised_for_the_request_and_left_alone_once_the_body_is_being_read()
    {
        var open = new DefaultHttpContext();
        var raised = new Limit();
        open.Features.Set<IHttpMaxRequestBodySizeFeature>(raised);
        var started = new DefaultHttpContext();
        var locked = new Limit(readOnly: true);
        started.Features.Set<IHttpMaxRequestBodySizeFeature>(locked);

        AttachmentBodyLimit.Raise(open, AttachmentLimits.MaxRequestBytes);
        AttachmentBodyLimit.Raise(started, AttachmentLimits.MaxRequestBytes);
        AttachmentBodyLimit.Raise(new DefaultHttpContext(), AttachmentLimits.MaxRequestBytes);

        Assert.Equal(AttachmentLimits.MaxBytes + 64 * 1024, raised.MaxRequestBodySize);
        Assert.Equal(30_000_000, locked.MaxRequestBodySize);
    }

    [Fact]
    public void The_registered_cap_is_the_50_MiB_of_core()
    {
        using var provider = new ServiceCollection().AddAttachments().BuildServiceProvider();

        Assert.Equal(52_428_800L, provider.GetRequiredService<AttachmentSettings>().MaxBytes);
    }

    private static DefaultHttpContext From(string address, ServiceProvider services)
    {
        var context = new DefaultHttpContext { RequestServices = services };
        context.Connection.RemoteIpAddress = IPAddress.Parse(address);
        context.Response.Body = new MemoryStream();
        return context;
    }

    [Theory]
    [InlineData("upload", 20)]
    [InlineData("download", 100)]
    public async Task A_policy_limit_filter_refuses_the_request_after_the_permit_limit_for_that_client_only(string policy, int permits)
    {
        using var services = new ServiceCollection().AddLogging().AddProblemDetails().BuildServiceProvider();
        var filter = new PolicyLimitFilter(policy);
        var address = $"198.51.100.{200 + permits % 50}";
        var calls = 0;
        ValueTask<object?> Next(EndpointFilterInvocationContext _)
        {
            calls++;
            return ValueTask.FromResult<object?>("ok");
        }

        for (var i = 0; i < permits; i++)
        {
            var allowed = await filter.InvokeAsync(EndpointFilterInvocationContext.Create(From(address, services)), Next);
            Assert.Equal("ok", allowed);
        }

        var refusedContext = From(address, services);
        var refused = await filter.InvokeAsync(EndpointFilterInvocationContext.Create(refusedContext), Next);
        var other = await filter.InvokeAsync(EndpointFilterInvocationContext.Create(From("203.0.113.77", services)), Next);

        Assert.Equal(permits + 1, calls);
        Assert.NotEqual("ok", refused);
        Assert.Equal(StatusCodes.Status429TooManyRequests, refusedContext.Response.StatusCode);
        Assert.True(refusedContext.Response.Headers.ContainsKey("Retry-After"));
        refusedContext.Response.Body.Position = 0;
        Assert.Contains(RateLimitPolicies.Get(policy).Detail, await new StreamReader(refusedContext.Response.Body).ReadToEndAsync());
        Assert.Equal("ok", other);
    }

    [Theory]
    [InlineData("plan.pdf", "attachment; filename=\"plan.pdf\"; filename*=UTF-8''plan.pdf")]
    [InlineData("a b.pdf", "attachment; filename=\"a b.pdf\"; filename*=UTF-8''a%20b.pdf")]
    [InlineData("x\"y\\z;w%v.pdf", "attachment; filename=\"x_y_z_w_v.pdf\"; filename*=UTF-8''x%22y%5Cz%3Bw%25v.pdf")]
    [InlineData("café.pdf", "attachment; filename=\"caf_.pdf\"; filename*=UTF-8''caf%C3%A9.pdf")]
    [InlineData("\U0001F600.txt", "attachment; filename=\"__.txt\"; filename*=UTF-8''%F0%9F%98%80.txt")]
    public void The_download_header_is_always_an_attachment_with_a_safe_ascii_form_and_an_encoded_one(string name, string expected)
    {
        Assert.Equal(expected, AttachmentDownloadResult.Disposition(name));
    }
}
