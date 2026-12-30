using System.Reflection;

/// <summary>For update tests only: a published copy, started with this as its .NET startup hook, looks for updates at the
/// local page in FEED_HOOK instead of GitHub. Nothing in the copy itself is changed.</summary>
internal class StartupHook
{
    public static void Initialize() => new Thread(Redirect) { IsBackground = true }.Start();

    private static void Redirect()
    {
        const BindingFlags Any = BindingFlags.Static | BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic;
        string page = Environment.GetEnvironmentVariable("FEED_HOOK")!;
        for (int i = 0; i < 6000; i++, Thread.Sleep(5))
        {
            Assembly? core = AppDomain.CurrentDomain.GetAssemblies().FirstOrDefault(assembly => assembly.GetName().Name == "Axiom.Core");
            if (core?.GetType("Malx_AI.UpdateCheckService")?.GetProperty("Source", Any) is not { } property || property.GetValue(null) is not { } source)
                continue;
            object Part(string name) => source.GetType().GetProperty(name, Any)!.GetValue(source)!;
            // The app sets its own source once, a moment after its start; that one is replaced.
            if ((string)Part("Url") != page)
                property.SetValue(null, source.GetType().GetConstructors(Any).First(made => made.GetParameters().Length == 3).Invoke([page, Part("Parse"), Part("Installed")]));
        }
    }
}
