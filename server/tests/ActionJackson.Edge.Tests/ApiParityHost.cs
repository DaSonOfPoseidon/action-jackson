using System.Net;
using ActionJackson.Edge.Platform;
using ActionJackson.Api.Attachments;
using Microsoft.AspNetCore.Mvc.Testing;

namespace ActionJackson.Edge.Tests;

// The real API (its Program: the factory takes any public type of its assembly, and Edge's own Program would make the name ambiguous) with no database behind it, to compare what it answers with what the edge answers from its snapshot. Only
// requests that are answered before the API touches its database can be compared: a bad query or body, a rate limit.
internal sealed class ApiParityHost : IDisposable
{
    private readonly WebApplicationFactory<AttachmentSettings> factory;
    private readonly string key = EdgeHost.NewKey();

    public ApiParityHost()
    {
        var closed = new Uri(FakeApi.ClosedUrl());
        factory = new WebApplicationFactory<AttachmentSettings>().WithWebHostBuilder(builder =>
        {
            builder.UseSetting("ConnectionStrings:Postgres", $"Host=127.0.0.1;Port={closed.Port};Database=none;Username=none;Timeout=1");
            builder.UseSetting("Database:MigrateOnStartup", "false");
            builder.UseSetting("Edge:Key", key);
        });
        Client = factory.CreateClient();
    }

    public HttpClient Client { get; }

    // A request as the edge sends it: its key and a client address.
    public HttpRequestMessage Request(HttpMethod method, string path, string client = "198.51.100.1")
    {
        var request = new HttpRequestMessage(method, path);
        request.Headers.TryAddWithoutValidation(EdgeHeaders.Key, key);
        request.Headers.TryAddWithoutValidation(EdgeHeaders.ClientIp, client);
        return request;
    }

    public void Dispose()
    {
        Client.Dispose();
        factory.Dispose();
    }
}
