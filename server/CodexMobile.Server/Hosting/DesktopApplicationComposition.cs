using CodexMobile.Core.Hosting;
using CodexMobile.Infrastructure.Hosting;

namespace CodexMobile.Server.Hosting;

public static class DesktopApplicationComposition
{
    public static void AddDesktopApplication(this IServiceCollection services)
    {
        services.AddSingleton<IDesktopApplicationHost>(provider =>
        {
            var settings = provider.GetRequiredService<ServerSettings>();
            return new BridgeApplicationHost(settings.HostControlEnabled, settings.StateDirectory);
        });
        services.AddSingleton<DesktopApplication>();
    }
}
