using System;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Threading;

namespace Malx_AI
{
    /// <summary>The cat shows what the app is doing: small in the title bar, and in a window of its own for people who look elsewhere.</summary>
    public partial class MainWindow
    {
        private enum ReplyEnd { Answered, Stopped, Failed }

        private readonly CatMoodTracker _cat = new();
        private readonly DispatcherTimer _catTimer = new() { Interval = TimeSpan.FromSeconds(1) };
        private CatWindow? _catWindow;
        private ReplyEnd _replyEnd;
        private bool _isLoadingCatSetting;

        private void SetUpCat()
        {
            _catTimer.Tick += (_, _) => ShowCat(); // Done, undone and asleep come and go with time.
            _catTimer.Start();
            Activated += (_, _) => ShowCat();
            WorkplaceViewControl.RunStartedOrEnded += ShowCat;
            ShowCat();
            Loaded += (_, _) =>
            {
                if (_catWindow == null && _database?.GetSetting(CatMoods.WindowSetting) == "true")
                    ShowCatWindow(true);
            };
        }

        /// <summary>The app is closing. Whether the cat had its window stays remembered.</summary>
        private void CloseCat()
        {
            _catTimer.Stop();
            _catWindow?.Close();
            _catWindow = null;
        }

        private void CatButton_Click(object sender, RoutedEventArgs e) => ShowCatWindow(_catWindow == null);

        private void CatWindowToggle_Changed(object sender, RoutedEventArgs e)
        {
            if (!_isLoadingCatSetting)
                ShowCatWindow(CatWindowToggle.IsChecked == true);
        }

        private void ShowCatWindow(bool show)
        {
            if (show == (_catWindow != null))
                return;
            _database?.SaveSetting(CatMoods.WindowSetting, show ? "true" : "false");
            if (show)
            {
                _catWindow = new CatWindow(_database?.GetSetting(CatMoods.PlaceSetting));
                _catWindow.Dismissed += () => ShowCatWindow(false);
                _catWindow.Clicked += RestoreFromNotification;
                _catWindow.Moved += place => _database?.SaveSetting(CatMoods.PlaceSetting, place);
                ShowCat();
                _catWindow.Show();
            }
            else
            {
                _catWindow!.Close();
                _catWindow = null;
                ShowCat();
            }
            _isLoadingCatSetting = true;
            CatWindowToggle.IsChecked = show;
            _isLoadingCatSetting = false;
        }

        private void ShowCat()
        {
            var chat = new CatSituation(_isProcessing, Failed: _replyEnd == ReplyEnd.Failed, Stopped: _replyEnd == ReplyEnd.Stopped);
            _cat.Update(WorkplaceViewControl.Situation, chat, watched: IsActive && !_isHiddenInSystemTray, DateTime.UtcNow, WorkplaceViewControl.SituationDetail);
            TitleBarCat.Mood = _cat.Mood;
            AutomationProperties.SetName(CatButton, $"Yardcat is {CatMoods.Title(_cat.Mood).ToLowerInvariant()}");
            CatButton.ToolTip = $"{CatMoods.Title(_cat.Mood)}. {(_catWindow != null ? "Click to close the cat's window." : "Click to show the cat in its own small window.")}";
            _catWindow?.Show(_cat.Mood, _cat.Words);
        }
    }
}
