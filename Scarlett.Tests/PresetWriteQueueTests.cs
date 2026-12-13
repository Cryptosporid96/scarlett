using Scarlett.Services;
using System.Collections.Generic;
using Xunit;

namespace Scarlett.Tests
{
    /// <summary>
    /// The order game presets are written in (PresetWriteQueue): the worker is played by hand, one TakeNext at a time.
    /// A target is a game key, or null for the normal settings.
    /// </summary>
    public class PresetWriteQueueTests
    {
        /// <summary>What the worker writes from here until it stops, in order.</summary>
        private static List<string?> Drain(PresetWriteQueue<int> queue)
        {
            var written = new List<string?>();
            while (queue.TakeNext(out var key, out _)) written.Add(key);
            return written;
        }

        [Fact]
        public void ANewerRequestReplacesOneNotStarted()
        {
            var queue = new PresetWriteQueue<int>(null, known: true);
            Assert.True(queue.Request("a", 1)); // the worker is started
            Assert.False(queue.Request("b", 2)); // it is still starting: no second worker
            Assert.True(queue.TakeNext(out var key, out var job));
            Assert.Equal(("b", 2), (key, job));
            Assert.Empty(Drain(queue));
        }

        [Fact]
        public void ARequestDuringAWriteRunsAfterIt()
        {
            var queue = new PresetWriteQueue<int>(null, known: true);
            Assert.True(queue.Request("a", 1));
            Assert.True(queue.TakeNext(out var key, out _));
            Assert.Equal("a", key);
            Assert.True(queue.Running);
            Assert.False(queue.Request("b", 2)); // the worker is looping: it takes this next
            Assert.Equal(new string?[] { "b" }, Drain(queue));
            Assert.False(queue.Running);
            // Stopped: the next request starts it again.
            Assert.True(queue.Request("c", 3));
        }

        [Fact]
        public void FreezeThenResumeWithinTheSameSecondEndsOnTheResumesPreset()
        {
            // The freeze's normal settings had started when the resume asked for the preset: the preset follows them.
            var started = new PresetWriteQueue<int>("game", known: true);
            Assert.True(started.Request(null, 1));
            Assert.True(started.TakeNext(out var first, out _));
            Assert.Null(first);
            Assert.False(started.Request("game", 2));
            Assert.Equal(new string?[] { "game" }, Drain(started));

            // Not started yet: the resume cancels it, and nothing is written (the preset never left).
            var waiting = new PresetWriteQueue<int>("game", known: true);
            Assert.True(waiting.Request(null, 1));
            Assert.False(waiting.Request("game", 2));
            Assert.Empty(Drain(waiting));
        }

        [Fact]
        public void ResumeThenFreezeEndsOnTheNormalSettings()
        {
            var started = new PresetWriteQueue<int>(null, known: true);
            Assert.True(started.Request("game", 1));
            Assert.True(started.TakeNext(out var first, out _));
            Assert.Equal("game", first);
            Assert.False(started.Request(null, 2));
            Assert.Equal(new string?[] { null }, Drain(started));

            var waiting = new PresetWriteQueue<int>(null, known: true);
            Assert.True(waiting.Request("game", 1));
            Assert.False(waiting.Request(null, 2));
            Assert.Empty(Drain(waiting));
        }

        [Fact]
        public void TheSameRequestAgainIsOneWrite()
        {
            var queue = new PresetWriteQueue<int>(null, known: true);
            Assert.True(queue.Request("a", 1));
            Assert.False(queue.Request("a", 2));
            Assert.False(queue.Request("a", 3));
            Assert.True(queue.TakeNext(out var key, out var job));
            Assert.Equal(("a", 3), (key, job)); // with what was asked for last
            Assert.False(queue.Request("a", 4)); // being written: nothing more
            Assert.Empty(Drain(queue));
            Assert.False(queue.Request("a", 5)); // written: nothing more
            Assert.Empty(Drain(queue));
        }

        [Fact]
        public void AnUnfinishedSwitchIsWrittenOnceMoreThenTakenAsDone()
        {
            // Scarlett closed while "a" was being written: the settings say "a", the device may have part of it.
            var queue = new PresetWriteQueue<int>("a", known: false);
            Assert.True(queue.Request("a", 1));
            Assert.Equal(new string?[] { "a" }, Drain(queue));
            Assert.False(queue.Request("a", 2));
            Assert.Empty(Drain(queue));
        }

        [Fact]
        public void ClosingDropsWhatWaitsButNotTheWriteUnderWay()
        {
            var queue = new PresetWriteQueue<int>(null, known: true);
            Assert.True(queue.Request("a", 1));
            Assert.True(queue.TakeNext(out _, out _));
            Assert.False(queue.Request("b", 2));
            Assert.True(queue.Drop());
            Assert.False(queue.Drop());
            Assert.Empty(Drain(queue)); // "a" finishes, "b" never starts
        }

        [Fact]
        public void AfterAnUnfinishedSwitchTheKeptNormalSettingsStillCount()
        {
            var kept = new Scarlett.Models.PresetValues { Width = 1920, Height = 1200 };
            var live = new Scarlett.Models.PresetValues { Width = 1280, Height = 800 };
            // Closed while the normal settings were being put back: none is in force, but the device may have part of the preset.
            Assert.Same(kept, GamePresetRules.Normal(null, kept, live, unfinished: true));
            Assert.Same(live, GamePresetRules.Normal(null, kept, live, unfinished: false));
            Assert.Same(live, GamePresetRules.Normal(null, null, live, unfinished: true));
        }
    }
}
