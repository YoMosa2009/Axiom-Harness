using System;

namespace Malx_AI
{
    /// <summary>What the cat shows about the app.</summary>
    public enum CatMood { Ready, Working, NeedsYou, Done, Undo, Asleep }

    /// <summary>What the app is doing right now, as the cat sees it.</summary>
    /// <param name="Working">An answer or an agent run is going.</param>
    /// <param name="Waiting">The run stands still until the person answers.</param>
    /// <param name="Failed">The last run ended with an error.</param>
    /// <param name="Stopped">The last run was stopped by the person.</param>
    /// <param name="Undone">How often changes were put back since the start.</param>
    /// <param name="Watched">The person has the app in front of them.</param>
    /// <param name="Asks">The last answer ends with a question only the person can answer.</param>
    public readonly record struct CatSituation(bool Working, bool Waiting = false, bool Failed = false, bool Stopped = false, int Undone = 0, bool Watched = false, bool Asks = false);

    /// <summary>The cat's drawings and words. The same on Windows, Mac and Linux; the shapes are those of the brand kit, on a 64 by 64 square.</summary>
    public static class CatMoods
    {
        /// <summary>The colours of the brand kit. The cat keeps them in every theme.</summary>
        public const string Lawn = "#6CC24A", Cat = "#14170F", EyeLight = "#FFF6D6", Hedge = "#22380F";

        /// <summary>Settings: whether the cat has a window of its own, and where it was put ("x,y" in screen pixels).</summary>
        public const string WindowSetting = "show_cat_window", PlaceSetting = "cat_window_place";

        /// <summary>The light behind the face, seen through the eyes and the nose.</summary>
        public const string Eyes = "M15 20h34v26H40v9H24v-9H15z";

        public static string Shape(CatMood mood) => mood switch
        {
            CatMood.Ready => "M9 9.5C9 6.9 12 5.5 14 7.2L24.5 16C29.4 14.58 34.6 14.58 39.5 16L50 7.2C52 5.5 55 6.9 55 9.5V36C55 48.7 44.7 57 32 57C19.3 57 9 48.7 9 36ZM28.2 38.16Q26.87 36.96 25.66 38.3Q24.46 39.63 25.8 40.84L30.2 44.8V50Q30.2 51.8 32 51.8Q33.8 51.8 33.8 50V44.8L38.2 40.84Q39.54 39.63 38.34 38.3Q37.13 36.96 35.8 38.16L32 41.58ZM21.75 27C19.96 27 18.5 28.46 18.5 30.25V33.75C18.5 35.54 19.96 37 21.75 37C23.54 37 25 35.54 25 33.75V30.25C25 28.46 23.54 27 21.75 27ZM42.25 27C40.46 27 39 28.46 39 30.25V33.75C39 35.54 40.46 37 42.25 37C44.04 37 45.5 35.54 45.5 33.75V30.25C45.5 28.46 44.04 27 42.25 27Z",
            CatMood.Working => "M9 9.5C9 6.9 12 5.5 14 7.2L24.5 16C29.4 14.58 34.6 14.58 39.5 16L50 7.2C52 5.5 55 6.9 55 9.5V36C55 48.7 44.7 57 32 57C19.3 57 9 48.7 9 36ZM28.2 38.16Q26.87 36.96 25.66 38.3Q24.46 39.63 25.8 40.84L30.2 44.8V50Q30.2 51.8 32 51.8Q33.8 51.8 33.8 50V44.8L38.2 40.84Q39.54 39.63 38.34 38.3Q37.13 36.96 35.8 38.16L32 41.58ZM44.45 27C42.66 27 41.2 28.46 41.2 30.25V33.75C41.2 35.54 42.66 37 44.45 37C46.24 37 47.7 35.54 47.7 33.75V30.25C47.7 28.46 46.24 27 44.45 27ZM23.95 27C22.16 27 20.7 28.46 20.7 30.25V33.75C20.7 35.54 22.16 37 23.95 37C25.74 37 27.2 35.54 27.2 33.75V30.25C27.2 28.46 25.74 27 23.95 27Z",
            CatMood.NeedsYou => "M9 9.5C9 6.9 12 5.5 14 7.2L24.5 16C29.4 14.58 34.6 14.58 39.5 16L50 7.2C52 5.5 55 6.9 55 9.5V36C55 48.7 44.7 57 32 57C19.3 57 9 48.7 9 36ZM21.75 24C19.38 24 17.45 25.93 17.45 28.3V33.7C17.45 36.07 19.38 38 21.75 38C24.12 38 26.05 36.07 26.05 33.7V28.3C26.05 25.93 24.12 24 21.75 24ZM42.25 24C39.88 24 37.95 25.93 37.95 28.3V33.7C37.95 36.07 39.88 38 42.25 38C44.62 38 46.55 36.07 46.55 33.7V28.3C46.55 25.93 44.62 24 42.25 24ZM28.2 38.16Q26.87 36.96 25.66 38.3Q24.46 39.63 25.8 40.84L30.2 44.8V50Q30.2 51.8 32 51.8Q33.8 51.8 33.8 50V44.8L38.2 40.84Q39.54 39.63 38.34 38.3Q37.13 36.96 35.8 38.16L32 41.58Z",
            CatMood.Done => "M9 9.5C9 6.9 12 5.5 14 7.2L24.5 16C29.4 14.58 34.6 14.58 39.5 16L50 7.2C52 5.5 55 6.9 55 9.5V36C55 48.7 44.7 57 32 57C19.3 57 9 48.7 9 36ZM28.2 38.16Q26.87 36.96 25.66 38.3Q24.46 39.63 25.8 40.84L30.2 44.8V50Q30.2 51.8 32 51.8Q33.8 51.8 33.8 50V44.8L38.2 40.84Q39.54 39.63 38.34 38.3Q37.13 36.96 35.8 38.16L32 41.58ZM16.24 34.32Q15.9 35.1 16.12 35.66Q16.34 36.22 17.12 36.56Q18.67 37.24 19.36 35.68Q20.89 32.2 21.75 32.2Q22.61 32.2 24.14 35.68Q24.83 37.24 26.38 36.56Q27.16 36.22 27.38 35.66Q27.6 35.1 27.26 34.32Q24.84 28.8 21.75 28.8Q18.66 28.8 16.24 34.32ZM36.74 34.32Q36.06 35.87 37.62 36.56Q39.17 37.24 39.86 35.68Q41.39 32.2 42.25 32.2Q43.11 32.2 44.64 35.68Q45.33 37.24 46.88 36.56Q48.44 35.87 47.76 34.32Q45.34 28.8 42.25 28.8Q39.16 28.8 36.74 34.32Z",
            CatMood.Undo => "M9 9.5C9 6.9 12 5.5 14 7.2L24.5 16C29.4 14.58 34.6 14.58 39.5 16L50 7.2C52 5.5 55 6.9 55 9.5V36C55 48.7 44.7 57 32 57C19.3 57 9 48.7 9 36ZM28.2 38.16Q26.87 36.96 25.66 38.3Q24.46 39.63 25.8 40.84L30.2 44.8V50Q30.2 51.8 32 51.8Q33.8 51.8 33.8 50V44.8L38.2 40.84Q39.54 39.63 38.34 38.3Q37.13 36.96 35.8 38.16L32 41.58ZM40.05 27C38.26 27 36.8 28.46 36.8 30.25V33.75C36.8 35.54 38.26 37 40.05 37C41.84 37 43.3 35.54 43.3 33.75V30.25C43.3 28.46 41.84 27 40.05 27ZM19.55 27C17.76 27 16.3 28.46 16.3 30.25V33.75C16.3 35.54 17.76 37 19.55 37C21.34 37 22.8 35.54 22.8 33.75V30.25C22.8 28.46 21.34 27 19.55 27Z",
            CatMood.Asleep => "M9 9.5C9 6.9 12 5.5 14 7.2L24.5 16C29.4 14.58 34.6 14.58 39.5 16L50 7.2C52 5.5 55 6.9 55 9.5V36C55 48.7 44.7 57 32 57C19.3 57 9 48.7 9 36ZM28.2 38.16Q26.87 36.96 25.66 38.3Q24.46 39.63 25.8 40.84L30.2 44.8V50Q30.2 51.8 32 51.8Q33.8 51.8 33.8 50V44.8L38.2 40.84Q39.54 39.63 38.34 38.3Q37.13 36.96 35.8 38.16L32 41.58ZM19.22 31.07Q18.29 29.65 16.87 30.58Q15.45 31.51 16.38 32.93Q18.86 36.7 21.75 36.7Q24.64 36.7 27.12 32.93Q28.05 31.51 26.63 30.58Q25.21 29.65 24.28 31.07Q22.81 33.3 21.75 33.3Q20.69 33.3 19.22 31.07ZM39.72 31.07Q38.79 29.65 37.37 30.58Q35.95 31.51 36.88 32.93Q39.36 36.7 42.25 36.7Q45.14 36.7 47.62 32.93Q48.55 31.51 47.13 30.58Q45.71 29.65 44.78 31.07Q43.31 33.3 42.25 33.3Q41.19 33.3 39.72 31.07Z",
            _ => throw new ArgumentOutOfRangeException(nameof(mood)),
        };

        /// <summary>The usual sentence under a mood.</summary>
        public static string Words(CatMood mood) => mood switch
        {
            CatMood.Working => "Working on it.",
            CatMood.NeedsYou => "I have a question for you.",
            CatMood.Done => "All done. Have a look.",
            CatMood.Undo => "Your files are back as they were.",
            CatMood.Asleep => "Nothing to do. Click me to wake me up.",
            _ => "Waiting for your next task.",
        };

        public static string Title(CatMood mood) => mood switch
        {
            CatMood.Ready => "Ready",
            CatMood.Working => "Working",
            CatMood.NeedsYou => "Needs you",
            CatMood.Done => "Done",
            CatMood.Undo => "Undone",
            CatMood.Asleep => "Asleep",
            _ => throw new ArgumentOutOfRangeException(nameof(mood)),
        };
    }

    /// <summary>Decides the cat's mood from what the app is doing. No window and no clock of its own, so that every step can be tested.</summary>
    public sealed class CatMoodTracker
    {
        internal static readonly TimeSpan UndoShown = TimeSpan.FromSeconds(8), DoneSeen = TimeSpan.FromSeconds(6), SleepsAfter = TimeSpan.FromMinutes(10);

        public CatMood Mood { get; private set; } = CatMood.Ready;

        /// <summary>One plain sentence under the mood.</summary>
        public string Words { get; private set; } = string.Empty;

        private CatSituation _before;
        private DateTime _lastActivity, _undoneAt = DateTime.MinValue;
        private DateTime? _seenSince;
        // What a finished run left to look at: Done, or NeedsYou after an error.
        private CatMood? _result;

        private bool _chatWasLast;

        /// <summary>Workplace and Chat are two; the cat shows how the newer one of them ended.</summary>
        /// <param name="detail">What the Workplace says it is doing, or what it asks.</param>
        public void Update(CatSituation work, CatSituation chat, bool watched, DateTime time, string? detail)
        {
            if (work.Working || chat.Working)
                _chatWasLast = !work.Working;
            CatSituation newer = _chatWasLast ? chat : work;
            Update(newer with { Working = work.Working || chat.Working, Waiting = work.Waiting, Undone = work.Undone, Watched = watched },
                time, work.Working ? detail : chat.Working ? "Writing an answer." : null);
        }

        /// <param name="detail">What the app says it is doing, or what it asks. Only used while it works or waits.</param>
        public void Update(CatSituation now, DateTime time, string? detail = null)
        {
            if (now.Undone > _before.Undone)
                _undoneAt = time;
            if (now.Working)
                _result = null;
            else if (_before.Working)
            {
                _result = now.Stopped || now.Undone > _before.Undone ? null : now.Failed || now.Asks ? CatMood.NeedsYou : CatMood.Done;
                _seenSince = null;
            }

            // A result stays until the person has had the app in front of them for a moment.
            if (_result != null && now.Watched)
            {
                _seenSince ??= time;
                if (time - _seenSince >= DoneSeen)
                    _result = null;
            }
            else
                _seenSince = null;

            if (_lastActivity == default || now.Working || now.Watched || _result != null || now.Undone > _before.Undone)
                _lastActivity = time;
            _before = now;

            Mood = now.Waiting ? CatMood.NeedsYou
                : now.Working ? CatMood.Working
                : time - _undoneAt < UndoShown ? CatMood.Undo
                : _result ?? (time - _lastActivity >= SleepsAfter ? CatMood.Asleep : CatMood.Ready);
            Words = (now.Working || now.Waiting) && !string.IsNullOrWhiteSpace(detail) ? detail.Trim()
                : Mood == CatMood.NeedsYou && !now.Waiting ? now.Asks ? "The answer ends with a question for you." : "Something went wrong. Have a look."
                : CatMoods.Words(Mood);
        }
    }
}
