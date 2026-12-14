using System.Net;
using System.Net.Http.Headers;
using ActionJackson.Core.Attachments;
using ActionJackson.Edge.Platform;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Hosting.Server;
using Microsoft.AspNetCore.Hosting.Server.Features;
using Microsoft.Extensions.Configuration;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;

namespace ActionJackson.Edge.Tests;

// The edge's body limit, on a real Kestrel (TestServer has no limit to test): the framework's default (about 30 MB) stays for
// every path, and exactly the attachment upload path may carry a 50 MiB file and its multipart framing.
public sealed class UploadLimitTests
{
    private const string Upload = "/api/admin/lan/quotes/12345678/attachments";

    // A body of zeros that is generated as it is read, so a 51 MiB request never exists in memory.
    private sealed class ZeroStream(long length) : Stream
    {
        private long position;

        public override bool CanRead => true;

        public override bool CanSeek => false;

        public override bool CanWrite => false;

        public override long Length => length;

        public override long Position
        {
            get => position;
            set => throw new NotSupportedException();
        }

        public override int Read(byte[] buffer, int offset, int count) => Read(buffer.AsSpan(offset, count));

        public override int Read(Span<byte> buffer)
        {
            var n = (int)Math.Min(buffer.Length, length - position);
            buffer[..n].Clear();
            position += n;
            return n;
        }

        public override ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancellationToken = default) =>
            ValueTask.FromResult(Read(buffer.Span));

        public override void Flush()
        {
        }

        public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();

        public override void SetLength(long value) => throw new NotSupportedException();

        public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();
    }

    // The real edge pipeline on Kestrel at 127.0.0.1 (a free port), in front of the API at apiUrl.
    private static async Task<(WebApplication App, HttpClient Client)> StartEdgeAsync(string apiUrl)
    {
        var root = new WebRoot();
        var data = new DataDir();
        var builder = WebApplication.CreateBuilder(new WebApplicationOptions { EnvironmentName = "Production" });
        builder.WebHost.UseUrls("http://127.0.0.1:0");
        builder.Configuration.AddInMemoryCollection(new Dictionary<string, string?>
        {
            ["Edge:Key"] = EdgeHost.NewKey(),
            ["Edge:ApiUrl"] = apiUrl,
            ["Edge:WebRoot"] = root.Path,
            ["Edge:TunnelPort"] = "1",
            ["Edge:DataDir"] = data.Path,
        });
        builder.Logging.ClearProviders();
        builder.AddEdge();

        // This test counts the bodies the API receives: the edge's own snapshot and health requests are not its business.
        EdgeHost.RemoveWorker(builder.Services);
        var app = builder.Build();
        app.UseEdge();
        await app.StartAsync();
        var address = app.Services.GetRequiredService<IServer>().Features.Get<IServerAddressesFeature>()!.Addresses.Single();
        var client = new HttpClient { BaseAddress = new Uri(address), Timeout = TimeSpan.FromMinutes(2) };
        return (app, client);
    }

    private static HttpRequestMessage Post(string path, long bytes)
    {
        var content = new StreamContent(new ZeroStream(bytes));
        content.Headers.ContentLength = bytes;
        content.Headers.ContentType = new MediaTypeHeaderValue("application/octet-stream");
        return new HttpRequestMessage(HttpMethod.Post, path) { Content = content };
    }

    // The API counts the body it is given and answers with the count.
    private static readonly System.Collections.Concurrent.ConcurrentQueue<long> Counts = new();

    private static Task<FakeApi> CountingApi() => FakeApi.StartStreamingAsync(async context =>
    {
        long total = 0;
        var buffer = new byte[81920];
        int read;
        while ((read = await context.Request.Body.ReadAsync(buffer)) > 0)
        {
            total += read;
        }

        Counts.Enqueue(total);
        context.Response.ContentType = "text/plain";
        await context.Response.WriteAsync(total.ToString());
    });

    // Refused: an answer that is not a success, or the connection closed while the body was still being sent (what Kestrel does
    // to a body it will not take). Either way the API never sees a whole body of this size.
    private static async Task<bool> RefusedAsync(HttpClient http, HttpRequestMessage request)
    {
        try
        {
            using var response = await http.SendAsync(request);
            return !response.IsSuccessStatusCode;
        }
        catch (HttpRequestException)
        {
            return true;
        }
    }

    [Fact]
    public void The_edge_limit_is_the_core_one()
    {
        Assert.Equal(AttachmentLimits.MaxRequestBytes, UploadLimitMiddleware.AttachmentRequestBytes);
    }

    [Theory]
    [InlineData("/api/admin/lan/quotes/12345678/attachments", true)]
    [InlineData("/api/admin/car/invoices/INV-2026-0001/attachments", true)]
    [InlineData("/API/ADMIN/LAN/appointments/0198a7b2-0000-7000-8000-000000000001/attachments", true)]
    [InlineData("/api/admin/lan/quotes/12345678/attachments/", false)]
    [InlineData("/api/admin/lan/quotes/12345678/attachments/0198a7b2-0000-7000-8000-000000000001", false)]
    [InlineData("/api/admin/main/quotes/12345678/attachments", false)]
    [InlineData("/api/admin/lan/quotes/attachments", false)]
    [InlineData("/api/admin/lan/quotes/a/b/attachments", false)]
    [InlineData("/api/admin/lan/customers/12345678/attachments", false)]
    [InlineData("/api/lan/quotes", false)]
    [InlineData("/api/admin/lan/quotes/12345678", false)]
    [InlineData("/x/api/admin/lan/quotes/12345678/attachments", false)]
    [InlineData("/api/admin/lan/quotes/12345678/attachments%2F", false)]
    public void Only_the_attachment_upload_path_matches(string path, bool matches)
    {
        Assert.Equal(matches, UploadLimitMiddleware.IsUploadPath(path));
    }

    [Fact]
    public async Task A_body_of_exactly_the_upload_limit_reaches_the_api_whole()
    {
        await using var api = await CountingApi();
        var (app, client) = await StartEdgeAsync(api.Url);
        await using var edge = app;
        using var http = client;
        // 50 MiB of file and its framing: well over the 30 MB a Kestrel request may carry by default.
        var size = AttachmentLimits.MaxRequestBytes;

        using var response = await http.SendAsync(Post(Upload, size));

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Equal(size.ToString(), await response.Content.ReadAsStringAsync());
    }

    [Fact]
    public async Task A_body_over_the_upload_limit_does_not_reach_the_api()
    {
        await using var api = await CountingApi();
        var (app, client) = await StartEdgeAsync(api.Url);
        await using var edge = app;
        using var http = client;

        var refused = await RefusedAsync(http, Post(Upload, AttachmentLimits.MaxRequestBytes + 1));

        Assert.True(refused);
        Assert.DoesNotContain(AttachmentLimits.MaxRequestBytes + 1, Counts);
    }

    [Theory]
    [InlineData("/api/lan/consultations")]
    [InlineData("/api/admin/lan/quotes/12345678/attachments/0198a7b2-0000-7000-8000-000000000001")]
    [InlineData("/api/admin/lan/quotes/12345678/lines")]
    public async Task A_31_MB_post_to_any_other_path_is_still_refused_by_the_edge(string path)
    {
        await using var api = await CountingApi();
        var (app, client) = await StartEdgeAsync(api.Url);
        await using var edge = app;
        using var http = client;

        var refused = await RefusedAsync(http, Post(path, 31_000_000));

        Assert.True(refused);
        Assert.DoesNotContain(31_000_000L, Counts);
    }
}
