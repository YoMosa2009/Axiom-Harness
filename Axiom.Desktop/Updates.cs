using System.Reflection;
using Axiom.Core.Updates;

namespace Axiom.Desktop;

/// <summary>Sets up updates for this copy from what the build wrote into it.</summary>
internal static class Updates
{
    public static UpdateController Create(Func<Task> closeApp)
    {
        Assembly app = typeof(Updates).Assembly;
        string runtime = app.GetCustomAttributes<AssemblyMetadataAttribute>().First(data => data.Key == "AxiomRuntime").Value ?? string.Empty;
        string feed = PortRelease.PublicFeed;
#if DEV_SCRIPT
        feed = Environment.GetEnvironmentVariable("AXIOM_UPDATE_FEED") ?? feed;
#endif
        return new(PortInstall.Find(AppContext.BaseDirectory, runtime, app.GetName().Version!), feed, closeApp);
    }
}
