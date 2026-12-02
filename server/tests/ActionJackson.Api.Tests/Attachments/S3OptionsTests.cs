using ActionJackson.Api.Attachments;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;

namespace ActionJackson.Api.Tests.Attachments;

public class S3OptionsTests
{
    private static S3Options Full() => new()
    {
        ServiceUrl = "http://garage:3900",
        Region = "garage",
        Bucket = "aj-attachments",
        AccessKeyId = "GKabc",
        SecretAccessKey = "secret-value",
    };

    private static ValidateOptionsResult Validate(S3Options options) => new S3OptionsValidator().Validate(null, options);

    [Fact]
    public void No_setting_at_all_is_valid_and_not_enabled()
    {
        var options = new S3Options();

        Assert.False(options.Enabled);
        Assert.True(Validate(options).Succeeded);
    }

    [Fact]
    public void The_path_style_default_alone_does_not_turn_it_on()
    {
        Assert.False(new S3Options { ForcePathStyle = true }.Enabled);
    }

    [Fact]
    public void All_five_values_are_valid_and_enabled()
    {
        Assert.True(Full().Enabled);
        Assert.True(Validate(Full()).Succeeded);
    }

    [Theory]
    [InlineData("ServiceUrl")]
    [InlineData("Region")]
    [InlineData("Bucket")]
    [InlineData("AccessKeyId")]
    [InlineData("SecretAccessKey")]
    public void A_missing_value_names_its_setting_and_fails(string missing)
    {
        var options = Full();
        typeof(S3Options).GetProperty(missing)!.SetValue(options, "  ");

        var result = Validate(options);

        Assert.True(result.Failed);
        Assert.Contains($"S3:{missing}", result.FailureMessage);
        Assert.DoesNotContain("secret-value", result.FailureMessage);
    }

    [Theory]
    [InlineData("garage:3900")]
    [InlineData("ftp://garage:3900")]
    [InlineData("not a url")]
    public void A_service_url_that_is_not_http_fails_without_echoing_it(string url)
    {
        var options = Full();
        options.ServiceUrl = url;

        var result = Validate(options);

        Assert.True(result.Failed);
        Assert.Contains("S3:ServiceUrl", result.FailureMessage);
        Assert.DoesNotContain(url, result.FailureMessage);
    }

    [Fact]
    public void A_secret_alone_stops_the_host_and_never_appears_in_the_message()
    {
        using var factory = new WebApplicationFactory<Program>().WithWebHostBuilder(builder =>
        {
            builder.UseSetting("ConnectionStrings:Postgres", "Host=127.0.0.1;Port=1;Username=x;Password=x;Database=x");
            builder.UseSetting("Database:MigrateOnStartup", "false");
            builder.UseSetting("S3:SecretAccessKey", "only-the-secret");
        });

        var error = Assert.ThrowsAny<Exception>(() => factory.CreateClient());

        var text = error.ToString();
        Assert.Contains("S3:ServiceUrl", text);
        Assert.DoesNotContain("only-the-secret", text);
    }

    [Fact]
    public void With_no_setting_the_host_starts_and_the_store_is_the_disabled_one()
    {
        using var factory = new WebApplicationFactory<Program>().WithWebHostBuilder(builder =>
        {
            builder.UseSetting("ConnectionStrings:Postgres", "Host=127.0.0.1;Port=1;Username=x;Password=x;Database=x");
            builder.UseSetting("Database:MigrateOnStartup", "false");
        });
        using var client = factory.CreateClient();

        var store = factory.Services.GetRequiredService<IAttachmentStore>();

        Assert.False(store.IsConfigured);
    }

    [Fact]
    public async Task The_disabled_store_says_so_on_every_call()
    {
        var store = new DisabledAttachmentStore();
        using var content = new MemoryStream();

        var put = await Assert.ThrowsAsync<StorageUnavailableException>(() => store.PutAsync("k", content, 0, "text/plain", default));
        Assert.Equal("File storage is not set up.", put.Message);
        await Assert.ThrowsAsync<StorageUnavailableException>(() => store.GetAsync("k", default));
        await Assert.ThrowsAsync<StorageUnavailableException>(() => store.DeleteAsync("k", default));
    }
}
