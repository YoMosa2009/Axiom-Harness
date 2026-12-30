using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Threading;
using Malx_AI;

namespace Axiom.Desktop.Views;

/// <summary>The cat shows what the app is doing: small in the sidebar, and in a window of its own for people who look elsewhere.</summary>
public sealed partial class MainWindow
{
    private enum ReplyEnd { Answered, Stopped, Failed }

    private readonly CatMoodTracker _cat = new();
    private readonly DispatcherTimer _catTimer = new() { Interval = TimeSpan.FromSeconds(1) };
    private CatWindow? _catWindow;
    private ReplyEnd _replyEnd;
    private CatMood? _heldMood;

    internal bool HasCatWindow => _catWindow != null;
    internal CatMood CatShown => SidebarCat.Mood;

    /// <summary>The cat's window was opened or closed.</summary>
    internal event Action? CatWindowChanged;

    private void SetUpCat()
    {
        CatButton.Click += (_, _) => ShowCatWindow(!HasCatWindow);
        _catTimer.Tick += (_, _) => ShowCat(); // Done, undone and asleep come and go with time.
        _catTimer.Start();
        Activated += (_, _) => ShowCat();
        Closed += (_, _) =>
        {
            _catTimer.Stop();
            _catWindow?.Close();
        };
        ShowCat();
        OnceOpened(() =>
        {
            if (_session.Settings.Get(CatMoods.WindowSetting) == "true")
                ShowCatWindow(true);
        });
    }

    internal void ShowCatWindow(bool show)
    {
        if (show == HasCatWindow)
            return;
        _session.Settings.Set(CatMoods.WindowSetting, show ? "true" : "false");
        if (show)
        {
            _catWindow = new CatWindow();
            _catWindow.Dismissed += () => ShowCatWindow(false);
            _catWindow.Clicked += BringBack;
            _catWindow.Place(_session.Settings.Get(CatMoods.PlaceSetting));
            _catWindow.Moved += place => _catPlace = $"{place.X},{place.Y}";
            ShowCat();
            _catWindow.Show();
        }
        else
        {
            _catWindow!.Close();
            _catWindow = null;
            ShowCat();
        }
        CatWindowChanged?.Invoke();
    }

    private string? _catPlace;

    private void ShowCat()
    {
        // Moving sends many positions; one a second is enough to remember.
        if (_catPlace is { } place)
        {
            _catPlace = null;
            _session.Settings.Set(CatMoods.PlaceSetting, place);
        }
        CatSituation work = _workplace?.Workspace.Situation ?? new CatSituation(false);
        var chat = new CatSituation(_reply != null, Failed: _replyEnd == ReplyEnd.Failed, Stopped: _replyEnd == ReplyEnd.Stopped);
        _cat.Update(work, chat, watched: IsActive && !_hidden, DateTime.UtcNow, _workplace?.Workspace.SituationDetail);

        CatMood mood = _heldMood ?? _cat.Mood;
        if (SidebarCat.Mood != mood || ToolTip.GetTip(CatButton) == null)
        {
            SidebarCat.Mood = mood;
            AutomationProperties.SetName(CatButton, $"Yardcat is {CatMoods.Title(mood).ToLowerInvariant()}");
        }
        ToolTip.SetTip(CatButton, $"{CatMoods.Title(mood)}. {(HasCatWindow ? "Click to close the cat's window." : "Click to show the cat in its own small window.")}");
        _catWindow?.Show(mood, _heldMood == null ? _cat.Words : CatMoods.Words(mood));
    }

    /// <summary>Test builds: holds a mood, so that a picture can show it.</summary>
    internal void HoldCat(CatMood mood)
    {
        _heldMood = mood;
        ShowCat();
    }
}
