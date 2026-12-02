using CodexMobile.Core.Attachments;
using CodexMobile.Core.Persistence;
using CodexMobile.Infrastructure.Attachments;

namespace CodexMobile.Server.Hosting;

public static class AttachmentComposition
{
    public static void AddAttachmentStorage(this IServiceCollection services)
    {
        services.AddSingleton<IAttachmentFiles>(provider => new PrivateAttachmentFiles(provider.GetRequiredService<ServerSettings>().StateDirectory));
        services.AddSingleton<IStorageSpaceProbe>(provider => new FileSystemSpaceProbe(provider.GetRequiredService<ServerSettings>().StateDirectory));
        services.AddSingleton(provider => new StorageCapacity(provider.GetRequiredService<IStorageSpaceProbe>(), StorageCapacity.ParseReserve(provider.GetRequiredService<IConfiguration>()["Bff:UploadReserveBytes"] ?? Environment.GetEnvironmentVariable("CODEX_MOBILE_UPLOAD_RESERVE_BYTES"))));
        services.AddSingleton(provider => new AttachmentStore(new AttachmentDocuments(provider.GetRequiredService<IPrivateDocuments>()), provider.GetRequiredService<IAttachmentFiles>(), provider.GetRequiredService<StorageCapacity>(), provider.GetRequiredService<TimeProvider>()));
    }
}
