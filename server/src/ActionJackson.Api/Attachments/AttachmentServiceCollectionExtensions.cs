using ActionJackson.Core.Attachments;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Options;

namespace ActionJackson.Api.Attachments;

public static class AttachmentServiceCollectionExtensions
{
    // The attachment store and its settings. Settings are validated when the host starts: a half-set S3 configuration stops
    // startup with a message naming the setting, and no S3 setting at all is valid (the endpoints then answer 503).
    public static IServiceCollection AddAttachments(this IServiceCollection services)
    {
        services.AddOptions<S3Options>().BindConfiguration(S3Options.Section).ValidateOnStart();
        services.AddSingleton<IValidateOptions<S3Options>, S3OptionsValidator>();
        // The container disposes the S3 client with the host.
        services.AddSingleton<IAttachmentStore>(provider =>
        {
            var options = provider.GetRequiredService<IOptions<S3Options>>().Value;
            return options.Enabled ? new S3AttachmentStore(options) : new DisabledAttachmentStore();
        });
        services.TryAddSingleton(new AttachmentSettings(AttachmentLimits.MaxBytes));
        services.TryAddScoped<Admin.AttachmentAdmin>();
        return services;
    }
}
