using System;
using System.Linq;
using Malx_AI;
using Xunit;

namespace Malx_AI.Tests
{
    /// <summary>The cat shows what the app is doing. Time is a number here, nothing waits.</summary>
    public sealed class CatMoodTests
    {
        private readonly CatMoodTracker _cat = new();
        private DateTime _now = new(2026, 12, 27, 12, 0, 0, DateTimeKind.Utc);

        private CatMood After(double seconds, CatSituation situation, string? detail = null)
        {
            _now = _now.AddSeconds(seconds);
            _cat.Update(situation, _now, detail);
            return _cat.Mood;
        }

        private static readonly CatSituation Idle = new(false), Working = new(true), Waiting = new(true, Waiting: true);

        [Fact]
        public void ItIsReadyThenWorksThenIsDone()
        {
            Assert.Equal(CatMood.Ready, After(0, Idle));
            Assert.Equal(CatMood.Working, After(1, Working, "Building the answer."));
            Assert.Equal("Building the answer.", _cat.Words);
            Assert.Equal(CatMood.Done, After(30, Idle));
        }

        [Fact]
        public void AWaitingRunNeedsThePersonUntilTheyAnswer()
        {
            After(0, Working);
            Assert.Equal(CatMood.NeedsYou, After(1, Waiting, "May I run this command?"));
            Assert.Equal("May I run this command?", _cat.Words);
            Assert.Equal(CatMood.NeedsYou, After(3600, Waiting));
            Assert.Equal(CatMood.Working, After(1, Working));
        }

        [Fact]
        public void DoneStaysUntilItWasSeen()
        {
            After(0, Working);
            Assert.Equal(CatMood.Done, After(1, Idle));
            Assert.Equal(CatMood.Done, After(300, Idle));
            Assert.Equal(CatMood.Done, After(1, Idle with { Watched = true }));
            Assert.Equal(CatMood.Ready, After(6, Idle with { Watched = true }));
        }

        [Fact]
        public void ARunThatFailedNeedsThePersonAndAStoppedOneDoesNot()
        {
            After(0, Working);
            Assert.Equal(CatMood.NeedsYou, After(1, Idle with { Failed = true }));
            Assert.Equal(CatMood.NeedsYou, After(300, Idle with { Failed = true }));
            Assert.Equal(CatMood.NeedsYou, After(1, Idle with { Failed = true, Watched = true }));
            Assert.Equal(CatMood.Ready, After(6, Idle with { Failed = true, Watched = true }));
            After(1, Working);
            Assert.Equal(CatMood.Ready, After(1, Idle with { Stopped = true }));
        }

        [Fact]
        public void AnAnswerThatEndsWithAQuestionNeedsThePerson()
        {
            After(0, Working);
            Assert.Equal(CatMood.NeedsYou, After(1, Idle with { Asks = true }));
            Assert.Contains("question", _cat.Words);
            Assert.Equal(CatMood.Working, After(1, Working));
        }

        [Fact]
        public void PuttingChangesBackShowsForAMoment()
        {
            After(0, Idle);
            Assert.Equal(CatMood.Undo, After(1, Idle with { Undone = 1 }));
            Assert.Equal(CatMood.Undo, After(7, Idle with { Undone = 1 }));
            Assert.Equal(CatMood.Ready, After(2, Idle with { Undone = 1 }));
            Assert.Equal(CatMood.Undo, After(2, Idle with { Undone = 2 }));
            Assert.Equal(CatMood.Working, After(1, Working with { Undone = 2 }));
        }

        [Fact]
        public void RestoringFilesIsWorkThatEndsAsPutBack()
        {
            After(0, Working);
            Assert.Equal(CatMood.Undo, After(1, Idle with { Undone = 1 }));
            Assert.Equal(CatMood.Ready, After(20, Idle with { Undone = 1 }));
        }

        [Fact]
        public void ItFallsAsleepWhenNothingHappensAndWakesUp()
        {
            After(0, Idle);
            Assert.Equal(CatMood.Ready, After(599, Idle));
            Assert.Equal(CatMood.Asleep, After(2, Idle));
            Assert.Equal(CatMood.Ready, After(1, Idle with { Watched = true }));
            Assert.Equal(CatMood.Ready, After(3600, Idle with { Watched = true }));
            After(1, Idle);
            Assert.Equal(CatMood.Asleep, After(601, Idle));
            Assert.Equal(CatMood.Working, After(1, Working));
        }

        [Fact]
        public void AResultNobodySawStaysInsteadOfSleep()
        {
            After(0, Working);
            After(1, Idle);
            Assert.Equal(CatMood.Done, After(36000, Idle));
        }

        [Fact]
        public void OfChatAndWorkplaceTheNewerOneCounts()
        {
            CatMood Both(CatSituation work, CatSituation chat, string? detail = null)
            {
                _now = _now.AddSeconds(1);
                _cat.Update(work, chat, watched: false, _now, detail);
                return _cat.Mood;
            }
            CatSituation failed = Idle with { Failed = true };

            Assert.Equal(CatMood.Working, Both(Idle, Working));
            Assert.Equal("Writing an answer.", _cat.Words);
            Assert.Equal(CatMood.NeedsYou, Both(Idle, failed));
            Assert.Equal(CatMood.Working, Both(Working, failed, "Reading a file"));
            Assert.Equal("Reading a file", _cat.Words);
            Assert.Equal(CatMood.Done, Both(Idle, failed)); // The chat's old error is not the run's.
            Assert.Equal(CatMood.NeedsYou, Both(Waiting, Working, "May I?"));
            Assert.Equal("May I?", _cat.Words);
            Assert.Equal(CatMood.Undo, Both(Idle with { Undone = 1, Stopped = true }, failed));
        }

        [Fact]
        public void EveryMoodHasItsOwnDrawingAndWords()
        {
            CatMood[] moods = Enum.GetValues<CatMood>();
            Assert.Equal(6, moods.Select(CatMoods.Shape).Distinct().Count());
            Assert.Equal(6, moods.Select(CatMoods.Title).Distinct().Count());
            foreach (CatMood mood in moods) // The outline is the same cat, and the nose is there.
                Assert.StartsWith("M9 9.5C9 6.9 12 5.5 14 7.2L24.5 16", CatMoods.Shape(mood));
        }
    }
}
