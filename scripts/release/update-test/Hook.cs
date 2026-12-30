using System.IO;
using System.Reflection;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;

// Runs inside the real program (a .NET startup hook). UP_OUT = folder for the report, UP_ZIP or UP_DELTA = package, UP_TO = version.
internal class StartupHook
{
    public static void Initialize()
    {
        string line = string.Join(" ", Environment.GetCommandLineArgs().Select(a => a.Contains('\\') ? Path.GetFileName(a.TrimEnd('\\')) : a));
        Work.Say("process " + Path.GetFileName(Environment.ProcessPath) + " in " + Path.GetFileName(AppContext.BaseDirectory.TrimEnd('\\')) + ": " + line);
        if (line.Contains("apply-update")) return;
        new Thread(() => { try { Work.Go(); } catch (Exception ex) { Work.Say("HOOK " + ex); } }) { IsBackground = true }.Start();
    }
}

static class Work
{
    const BindingFlags Any = BindingFlags.Instance | BindingFlags.Static | BindingFlags.Public | BindingFlags.NonPublic;
    static readonly string Out = Environment.GetEnvironmentVariable("UP_OUT")!;
    static Assembly app = null!;
    internal static void Say(string text) => File.AppendAllText(Path.Combine(Out, "report.txt"), text + "\n");

    internal static void Go()
    {
        for (int i = 0; i < 600 && (Application.Current is null || !(bool)Application.Current.Dispatcher.Invoke(() => Application.Current.MainWindow is { IsLoaded: true })); i++) Thread.Sleep(200);
        Thread.Sleep(5000);
        Application.Current.Dispatcher.Invoke(Steps);
    }

    static object Get(object o, string name)
    {
        for (Type? t = o.GetType(); t != null; t = t.BaseType)
        {
            if (t.GetField(name, Any) is { } f) return f.GetValue(o)!;
            if (t.GetProperty(name, Any) is { } p) return p.GetValue(o)!;
        }
        throw new Exception(name);
    }

    static void Steps()
    {
        Application.Current.DispatcherUnhandledException += (_, e) => Say("UNHANDLED " + e.Exception);
        app = AppDomain.CurrentDomain.GetAssemblies().First(a => a.GetName().Name == "Malx_AI");
        Window window = Application.Current.MainWindow;
        string version = System.Diagnostics.FileVersionInfo.GetVersionInfo(Path.Combine(AppContext.BaseDirectory, "Malx_AI.dll")).ProductVersion ?? "";
        Say($"window '{window.Title}' version {version}, visible {window.IsVisible}");
        string to = Environment.GetEnvironmentVariable("UP_TO") ?? "";
        bool first = to.Length > 0 && !version.StartsWith(to);
        if (first || to.Length == 0 && Environment.GetEnvironmentVariable("UP_CHAT") == "1")
        {
            Type databaseType = app.GetType("Malx_AI.DatabaseService")!;
            using (var database = (IDisposable)Activator.CreateInstance(databaseType)!)
            {
                void Put(string key, string value) => databaseType.GetMethod("SaveSetting")!.Invoke(database, [databaseType.GetField(key, Any)!.GetValue(null), value]);
                Put("CustomEndpointBaseUrlSettingKey", "http://127.0.0.1:18080/v1"); Put("CustomEndpointModelIdSettingKey", "test-model");
                databaseType.GetMethod("SaveCustomEndpointApiKey")!.Invoke(database, ["test-key-not-real-123"]);
            }
            if (Environment.GetEnvironmentVariable("UP_SEED") is { } seed && !File.Exists(seed)) { File.WriteAllText(seed, ""); Say("model set, closing"); window.Close(); return; }
            Chat(window, "Remember the word heron");
        }
        Say("chat on screen: " + (Shows(window, "Remember the word heron") && ((TextBox)Get(window, "InputBox")).Text.Length == 0));
        Save(window, "v" + version.Split('+')[0]);
        if (!first)
        {
            using (var database = (IDisposable)Activator.CreateInstance(app.GetType("Malx_AI.DatabaseService")!)!)
                Say("key kept: " + (database.GetType().GetMethods(Any).Where(m => m.Name.Contains("CustomEndpointApiKey") && m.GetParameters().Length == 0).Select(m => m.Invoke(database, null) as string).FirstOrDefault(s => s != null) == "test-key-not-real-123"));
            window.Close(); return;
        }
        if (Environment.GetEnvironmentVariable("UP_STAY") == "1") { window.Close(); return; } // An installer does the update.
        Type service = app.GetType("Malx_AI.UpdateApplyService")!, check = app.GetType("Malx_AI.UpdateCheckResult")!;
        object result = Activator.CreateInstance(check)!;
        void Set(string name, object value) => check.GetProperty(name)!.SetValue(result, value);
        Set("LatestVersionTag", "v" + to); Set("LatestVersion", new Version(to + ".0")); Set("PackageKind", Enum.Parse(check.GetProperty("PackageKind")!.PropertyType, "Zip"));
        string? delta = Environment.GetEnvironmentVariable("UP_DELTA");
        Task task;
        if (string.IsNullOrEmpty(delta)) task = (Task)service.GetMethod("PrepareZipUpdateAsync", Any)!.Invoke(null, [result, Environment.GetEnvironmentVariable("UP_ZIP"), CancellationToken.None])!;
        else
        {
            Type asset = app.GetType("Malx_AI.UpdateDeltaAsset")!;
            object made = System.Runtime.CompilerServices.RuntimeHelpers.GetUninitializedObject(asset);
            string from = version.Split('+')[0];
            PropertyInfo baseVersion = asset.GetProperty("BaseVersion", Any)!;
            asset.GetField("<BaseVersion>k__BackingField", Any)!.SetValue(made, baseVersion.PropertyType == typeof(Version) ? new Version(from + ".0") : from);
            task = (Task)service.GetMethod("PrepareDeltaUpdateAsync", Any)!.Invoke(null, [result, made, delta, CancellationToken.None, null])!;
        }
        while (!task.IsCompleted) Pump(200);
        if (task.Exception != null) { Say("PREPARE " + task.Exception.InnerException); window.Close(); return; }
        object prepared = task.GetType().GetProperty("Result")!.GetValue(task)!;
        Say("staged program: " + Path.GetFileName((string)Get(prepared, "StagedExecutablePath")));
        service.GetMethod("LaunchPreparedUpdate", Any)!.Invoke(null, [prepared, Environment.ProcessId]);
        Say("helper started, closing"); window.Close();
    }

    static void Chat(Window window, string text)
    {
        ((ButtonBase)Get(window, "CustomEndpointModelButton")).RaiseEvent(new RoutedEventArgs(ButtonBase.ClickEvent)); Pump(1500);
        ((TextBox)Get(window, "InputBox")).Text = text; Pump(300);
        ((ButtonBase)Get(window, "SendButton")).RaiseEvent(new RoutedEventArgs(ButtonBase.ClickEvent)); Pump(10000);
    }

    static bool Shows(DependencyObject at, string text)
    {
        if (at is TextBlock block && block.IsVisible && new System.Windows.Documents.TextRange(block.ContentStart, block.ContentEnd).Text.Contains(text)) return true;
        if (at is RichTextBox rich && rich.IsVisible && new System.Windows.Documents.TextRange(rich.Document.ContentStart, rich.Document.ContentEnd).Text.Contains(text)) return true;
        if (at is TextBox box && box.Name != "InputBox" && box.IsVisible && box.Text.Contains(text)) return true;
        if (at is FlowDocumentScrollViewer { Document: { } document } && new System.Windows.Documents.TextRange(document.ContentStart, document.ContentEnd).Text.Contains(text)) return true;
        for (int i = 0; i < VisualTreeHelper.GetChildrenCount(at); i++)
            if (Shows(VisualTreeHelper.GetChild(at, i), text)) return true;
        return false;
    }

    static void Pump(int ms)
    {
        var frame = new DispatcherFrame();
        var timer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(ms) };
        timer.Tick += (_, _) => { timer.Stop(); frame.Continue = false; };
        timer.Start(); Dispatcher.PushFrame(frame);
    }

    static void Save(Window window, string name)
    {
        var element = (FrameworkElement)VisualTreeHelper.GetChild(window, 0);
        var visual = new DrawingVisual();
        using (DrawingContext draw = visual.RenderOpen()) draw.DrawRectangle(new VisualBrush(element) { Stretch = Stretch.None }, null, new Rect(0, 0, element.ActualWidth, element.ActualHeight));
        var bitmap = new RenderTargetBitmap((int)element.ActualWidth, (int)element.ActualHeight, 96, 96, PixelFormats.Pbgra32);
        bitmap.Render(visual);
        var encoder = new PngBitmapEncoder(); encoder.Frames.Add(BitmapFrame.Create(bitmap));
        using FileStream file = File.Create(Path.Combine(Out, name + ".png")); encoder.Save(file);
    }
}
