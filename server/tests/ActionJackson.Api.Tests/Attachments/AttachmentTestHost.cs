using System.Collections.Concurrent;
using ActionJackson.Api.Admin;
using ActionJackson.Api.Attachments;
using ActionJackson.Api.Tests.Admin;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http.Features;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;

namespace ActionJackson.Api.Tests.Attachments;

// An object store in memory, with the failures a test asks for. The real one has its own tests against Garage.
internal sealed class FakeAttachmentStore : IAttachmentStore
{
    public sealed record Stored(byte[] Bytes, string ContentType);

    public ConcurrentDictionary<string, Stored> Objects { get; } = new();

    public bool Configured { get; set; } = true;

    public bool FailPut { get; set; }

    public bool FailGet { get; set; }

    public bool FailDelete { get; set; }

    // Runs after an object is stored and before PutAsync returns: a test uses it to make the next step of the upload fail.
    public Func<string, Task>? AfterPut { get; set; }

    public int PutCalls { get; private set; }

    public int DeleteCalls { get; private set; }

    public bool IsConfigured => Configured;

    public void Reset()
    {
        Objects.Clear();
        Configured = true;
        FailPut = FailGet = FailDelete = false;
        AfterPut = null;
        PutCalls = DeleteCalls = 0;
    }

    public async Task PutAsync(string key, Stream content, long length, string contentType, CancellationToken cancellationToken)
    {
        PutCalls++;
        Check();
        if (FailPut)
        {
            throw new StorageUnavailableException("File storage is not available right now.");
        }

        content.Position = 0;
        var bytes = new byte[length];
        await content.ReadExactlyAsync(bytes, cancellationToken);
        Assert.Equal(length, content.Length);
        Objects[key] = new Stored(bytes, contentType);
        if (AfterPut is not null)
        {
            await AfterPut(key);
        }
    }

    public Task<AttachmentObject?> GetAsync(string key, CancellationToken cancellationToken)
    {
        Check();
        if (FailGet)
        {
            throw new StorageUnavailableException("File storage is not available right now.");
        }

        return Task.FromResult<AttachmentObject?>(
            Objects.TryGetValue(key, out var stored) ? new AttachmentObject(new MemoryStream(stored.Bytes), stored.Bytes.Length) : null);
    }

    public Task DeleteAsync(string key, CancellationToken cancellationToken)
    {
        DeleteCalls++;
        Check();
        if (FailDelete)
        {
            throw new StorageUnavailableException("File storage is not available right now.");
        }

        Objects.TryRemove(key, out _);
        return Task.CompletedTask;
    }

    private void Check()
    {
        if (!Configured)
        {
            throw new StorageUnavailableException("File storage is not set up.");
        }
    }
}

// A stand-in for Kestrel's body limit, which the test server has no feature for.
internal sealed class RecordingBodyLimit : IHttpMaxRequestBodySizeFeature
{
    public bool IsReadOnly => false;

    public long? MaxRequestBodySize { get; set; } = 30_000_000;
}

// Gives every request a RecordingBodyLimit and remembers the one of each path.
internal sealed class BodyLimitRecorder : IStartupFilter
{
    public ConcurrentDictionary<string, RecordingBodyLimit> ByPath { get; } = new();

    public Action<IApplicationBuilder> Configure(Action<IApplicationBuilder> next) => app =>
    {
        app.Use(async (context, run) =>
        {
            var feature = new RecordingBodyLimit();
            context.Features.Set<IHttpMaxRequestBodySizeFeature>(feature);
            ByPath[$"{context.Request.Method} {context.Request.Path}"] = feature;
            await run(context);
        });
        next(app);
    };
}

// The attachment test classes' one host: the admin application with the fake store, and an upload cap of 64 KiB so that the 413
// is tested without a 50 MiB body (the real cap is Core's, tested byte for byte there).
public sealed class SharedAttachmentHost : SharedAdminHost
{
    public const long TestCap = 64 * 1024;

    internal FakeAttachmentStore Store { get; } = new();

    internal BodyLimitRecorder BodyLimits { get; } = new();

    internal override Action<IServiceCollection>? Configure => services =>
    {
        services.RemoveAll<IAttachmentStore>();
        services.AddSingleton<IAttachmentStore>(Store);
        services.RemoveAll<AttachmentSettings>();
        services.AddSingleton(new AttachmentSettings(TestCap));
        services.AddSingleton<IStartupFilter>(BodyLimits);
    };
}

[CollectionDefinition(Name)]
public sealed class AttachmentCollection : ICollectionFixture<SharedAttachmentHost>
{
    public const string Name = "attachment-admin";
}
