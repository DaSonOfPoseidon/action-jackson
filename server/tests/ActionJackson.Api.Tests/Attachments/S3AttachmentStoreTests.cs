using System.Security.Cryptography;
using ActionJackson.Api.Attachments;

namespace ActionJackson.Api.Tests.Attachments;

// The real store, against the throwaway Garage. Every key starts with a prefix of its own, so a test never meets another's object.
public sealed class S3AttachmentStoreTests : IDisposable
{
    private readonly string prefix = $"tests/{Guid.NewGuid():N}";
    private readonly List<S3AttachmentStore> stores = [];

    private S3AttachmentStore Store(S3Options? options = null)
    {
        var store = new S3AttachmentStore(options ?? S3Environment.Options());
        stores.Add(store);
        return store;
    }

    private static async Task<byte[]> Drain(AttachmentObject found)
    {
        await using (found)
        {
            using var memory = new MemoryStream();
            await found.Content.CopyToAsync(memory);
            return memory.ToArray();
        }
    }

    public void Dispose()
    {
        foreach (var store in stores)
        {
            store.Dispose();
        }
    }

    [S3Fact]
    public async Task A_stored_object_comes_back_byte_for_byte()
    {
        var store = Store();
        var bytes = RandomNumberGenerator.GetBytes(300_000);
        using (var content = new MemoryStream(bytes))
        {
            await store.PutAsync($"{prefix}/a", content, bytes.Length, "application/pdf", CancellationToken.None);
        }

        var found = await store.GetAsync($"{prefix}/a", CancellationToken.None);

        Assert.NotNull(found);
        Assert.Equal(bytes.Length, found.Length);
        Assert.Equal(bytes, await Drain(found));
    }

    [S3Fact]
    public async Task A_file_stream_is_put_whole_and_a_large_object_is_streamed_back()
    {
        var store = Store();
        var path = Path.GetTempFileName();
        try
        {
            var bytes = RandomNumberGenerator.GetBytes(20 * 1024 * 1024);
            await File.WriteAllBytesAsync(path, bytes);
            await using (var file = new FileStream(path, FileMode.Open, FileAccess.Read))
            {
                await store.PutAsync($"{prefix}/big", file, file.Length, "application/octet-stream", CancellationToken.None);
            }

            var found = await store.GetAsync($"{prefix}/big", CancellationToken.None);
            Assert.NotNull(found);
            Assert.Equal(bytes.Length, found.Length);
            Assert.Equal(SHA256.HashData(bytes), SHA256.HashData(await Drain(found)));
        }
        finally
        {
            File.Delete(path);
        }
    }

    [S3Fact]
    public async Task An_object_of_no_bytes_is_stored()
    {
        var store = Store();
        using (var content = new MemoryStream())
        {
            await store.PutAsync($"{prefix}/empty", content, 0, "text/plain", CancellationToken.None);
        }

        var found = await store.GetAsync($"{prefix}/empty", CancellationToken.None);

        Assert.NotNull(found);
        Assert.Equal(0, found.Length);
        Assert.Empty(await Drain(found));
    }

    [S3Fact]
    public async Task A_missing_key_is_null_not_an_error()
    {
        Assert.Null(await Store().GetAsync($"{prefix}/never", CancellationToken.None));
    }

    [S3Fact]
    public async Task A_deleted_object_is_gone_and_deleting_a_missing_one_is_fine()
    {
        var store = Store();
        using (var content = new MemoryStream("x"u8.ToArray()))
        {
            await store.PutAsync($"{prefix}/gone", content, 1, "text/plain", CancellationToken.None);
        }

        await store.DeleteAsync($"{prefix}/gone", CancellationToken.None);
        await store.DeleteAsync($"{prefix}/gone", CancellationToken.None);
        await store.DeleteAsync($"{prefix}/never", CancellationToken.None);

        Assert.Null(await store.GetAsync($"{prefix}/gone", CancellationToken.None));
    }

    [S3Fact]
    public async Task A_key_shaped_like_the_real_ones_is_stored()
    {
        var store = Store();
        var key = $"{prefix}/lan/quote/0198a7b2-0000-7000-8000-000000000001";
        using (var content = new MemoryStream("x"u8.ToArray()))
        {
            await store.PutAsync(key, content, 1, "text/plain", CancellationToken.None);
        }

        Assert.NotNull(await store.GetAsync(key, CancellationToken.None));
    }

    [S3Fact]
    public async Task A_store_that_cannot_be_reached_is_unavailable()
    {
        var options = S3Environment.Options();
        options.ServiceUrl = "http://127.0.0.1:1";
        var store = Store(options);
        using var content = new MemoryStream("x"u8.ToArray());

        await Assert.ThrowsAsync<StorageUnavailableException>(
            () => store.PutAsync($"{prefix}/x", content, 1, "text/plain", CancellationToken.None));
        await Assert.ThrowsAsync<StorageUnavailableException>(() => store.GetAsync($"{prefix}/x", CancellationToken.None));
        await Assert.ThrowsAsync<StorageUnavailableException>(() => store.DeleteAsync($"{prefix}/x", CancellationToken.None));
    }

    [S3Fact]
    public async Task A_wrong_key_is_unavailable_not_missing()
    {
        var options = S3Environment.Options();
        options.SecretAccessKey = new string('0', 64);
        var store = Store(options);

        await Assert.ThrowsAsync<StorageUnavailableException>(() => store.GetAsync($"{prefix}/x", CancellationToken.None));
    }

    [S3Fact]
    public async Task A_missing_bucket_is_unavailable_not_missing()
    {
        var options = S3Environment.Options();
        options.Bucket = "aj-no-such-bucket";
        var store = Store(options);

        await Assert.ThrowsAsync<StorageUnavailableException>(() => store.GetAsync($"{prefix}/x", CancellationToken.None));
    }

    [S3Fact]
    public async Task A_cancelled_call_is_a_cancellation_not_an_outage()
    {
        var store = Store();
        using var cancelled = new CancellationTokenSource();
        await cancelled.CancelAsync();

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => store.GetAsync($"{prefix}/x", cancelled.Token));
    }

    [S3Fact]
    public async Task A_call_that_outlives_its_deadline_is_unavailable()
    {
        var store = Store();
        store.PutDeadline = TimeSpan.FromMilliseconds(1);
        using var content = new MemoryStream(RandomNumberGenerator.GetBytes(5 * 1024 * 1024));

        await Assert.ThrowsAsync<StorageUnavailableException>(
            () => store.PutAsync($"{prefix}/slow", content, content.Length, "application/octet-stream", CancellationToken.None));
    }
}
