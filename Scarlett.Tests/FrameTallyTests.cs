using Scarlett.Services;
using System;
using System.Linq;
using Xunit;

namespace Scarlett.Tests
{
    /// <summary>
    /// The frame counter's bookkeeping: presents from Windows' graphics events become frame times per process, with a
    /// Direct3D game's own presents winning over the kernel's copy of them, and old frames forgotten. Time is in
    /// milliseconds here (a clock of 1000 ticks a second), so the numbers read as they are.
    /// </summary>
    public sealed class FrameTallyTests
    {
        private const int Game = 100, Other = 200;
        private const ulong Chain = 0x7FF6_0000_1000, SecondChain = 0x7FF6_0000_2000;

        private static FrameTally Tally() => new(1000);

        /// <summary><paramref name="count"/> presents every <paramref name="every"/> ms, from <paramref name="from"/>; the time of the last.</summary>
        private static long Present(FrameTally tally, int pid, FrameSource source, ulong chain, long from, int count, long every)
        {
            long at = from;
            for (int i = 0; i < count; i++) { at = from + i * every; tally.Add(pid, source, chain, at); }
            return at;
        }

        [Fact]
        public void TheRateOverAWindowIsItsFramesOverTheTimeTheyTook()
        {
            var tally = Tally();
            // Two seconds at 25 ms a frame (40 fps), then one second at 33.3 ms (30 fps): the last second reads 30,
            // where the last 60 frames would still read 35.
            long at = Present(tally, Game, FrameSource.Dxgi, Chain, 10_000, 81, 25);
            for (int i = 1; i <= 30; i++) tally.Add(Game, FrameSource.Dxgi, Chain, at + i * 1000 / 30);
            long now = at + 1000;
            var rate = tally.RateOf(Game, now, TimeSpan.FromSeconds(1), 5);
            Assert.NotNull(rate);
            Assert.InRange(rate!.Value.Rate, 29.5, 30.5);
            Assert.Equal(30, rate.Value.Frames);
        }

        [Fact]
        public void TooFewFramesInTheWindowGiveNoRate()
        {
            var tally = Tally();
            long now = Present(tally, Game, FrameSource.Dxgi, Chain, 10_000, 61, 16);
            // The game stopped presenting 0.95 s ago: four frames are left in the last second.
            Assert.Null(tally.RateOf(Game, now + 950, TimeSpan.FromSeconds(1), 5));
            Assert.NotNull(tally.RateOf(Game, now + 100, TimeSpan.FromSeconds(1), 5));
            Assert.Null(tally.RateOf(Other, now, TimeSpan.FromSeconds(1), 5));
        }

        [Fact]
        public void TheTimeBetweenPresentsIsTheFrameTime()
        {
            var tally = Tally();
            long now = Present(tally, Game, FrameSource.Dxgi, Chain, 10_000, 11, 16);
            var frames = tally.FramesOf(Game, now);
            Assert.Equal(10, frames.Count); // the first present only starts the stream
            Assert.All(frames, ms => Assert.Equal(16, ms));
            Assert.Equal(new[] { Game }, tally.Processes(now));
        }

        [Fact]
        public void ADirect3DGamesKernelPresentsAreNotCountedTwice()
        {
            var tally = Tally();
            Present(tally, Game, FrameSource.Kernel, 0, 10_000, 61, 16);
            long now = Present(tally, Game, FrameSource.Dxgi, Chain, 10_000, 31, 32);
            Assert.Equal(30, tally.RecentFramesOf(Game, now).Count);
            Assert.All(tally.FramesOf(Game, now), ms => Assert.Equal(32, ms));
        }

        [Fact]
        public void AVulkanGameIsCountedByItsKernelPresents()
        {
            var tally = Tally();
            long now = Present(tally, Game, FrameSource.Kernel, 0, 10_000, 41, 8);
            Assert.Equal(40, tally.RecentFramesOf(Game, now).Count);
            Assert.All(tally.FramesOf(Game, now), ms => Assert.Equal(8, ms));
        }

        [Fact]
        public void KernelPresentsTakeOverWhenTheDirect3DOnesStop()
        {
            var tally = Tally();
            Present(tally, Game, FrameSource.Dxgi, Chain, 10_000, 31, 32);
            long now = Present(tally, Game, FrameSource.Kernel, 0, 10_000, 400, 10);
            // DXGI's last frame was at 10 960; the kernel's run until 13 990: more than two seconds later.
            Assert.All(tally.RecentFramesOf(Game, now), ms => Assert.Equal(10, ms));
        }

        [Fact]
        public void TheBusiestSwapChainIsTheGame()
        {
            var tally = Tally();
            Present(tally, Game, FrameSource.Dxgi, SecondChain, 10_000, 11, 100); // a launcher's or a video's swap chain
            long now = Present(tally, Game, FrameSource.Dxgi, Chain, 10_000, 61, 16);
            Assert.Equal(60, tally.RecentFramesOf(Game, now).Count);
            Assert.All(tally.FramesOf(Game, now), ms => Assert.Equal(16, ms));
        }

        [Fact]
        public void D3D9CountsLikeDxgi()
        {
            var tally = Tally();
            Present(tally, Game, FrameSource.Kernel, 0, 10_000, 61, 16);
            long now = Present(tally, Game, FrameSource.D3D9, Chain, 10_000, 21, 50);
            Assert.All(tally.FramesOf(Game, now), ms => Assert.Equal(50, ms));
        }

        [Fact]
        public void ProcessesAreKeptApart()
        {
            var tally = Tally();
            Present(tally, Game, FrameSource.Dxgi, Chain, 10_000, 61, 16);
            long now = Present(tally, Other, FrameSource.Dxgi, Chain, 10_000, 11, 100); // same pointer, another process
            Assert.All(tally.FramesOf(Game, now), ms => Assert.Equal(16, ms));
            Assert.All(tally.FramesOf(Other, now), ms => Assert.Equal(100, ms));
            Assert.Equal(new[] { Game, Other }, tally.Processes(now).OrderBy(p => p));
        }

        [Fact]
        public void APauseIsNotAFrame()
        {
            var tally = Tally();
            long last = Present(tally, Game, FrameSource.Dxgi, Chain, 10_000, 11, 16);
            long now = Present(tally, Game, FrameSource.Dxgi, Chain, last + 5_000, 11, 16);
            var frames = tally.FramesOf(Game, now);
            Assert.Equal(20, frames.Count);
            Assert.All(frames, ms => Assert.Equal(16, ms));
        }

        [Fact]
        public void PresentsOutOfOrderAreDropped()
        {
            var tally = Tally();
            tally.Add(Game, FrameSource.Dxgi, Chain, 10_000);
            tally.Add(Game, FrameSource.Dxgi, Chain, 10_016);
            tally.Add(Game, FrameSource.Dxgi, Chain, 10_008);
            tally.Add(Game, FrameSource.Dxgi, Chain, 10_016);
            tally.Add(Game, FrameSource.Dxgi, Chain, 10_032);
            Assert.Equal(new double[] { 16, 16 }, tally.FramesOf(Game, 10_032));
        }

        [Fact]
        public void OnlyRecentFramesCountAsPresentingNow()
        {
            var tally = Tally();
            long last = Present(tally, Game, FrameSource.Dxgi, Chain, 10_000, 61, 16);
            Assert.Equal(60, tally.RecentFramesOf(Game, last + 500).Count);
            Assert.Empty(tally.RecentFramesOf(Game, last + 2_500));
            Assert.Empty(tally.Processes(last + 2_500));
            // Still kept for the 1% low until they are 20 seconds old.
            Assert.Equal(60, tally.FramesOf(Game, last + 2_500).Count);
        }

        [Fact]
        public void OldFramesAndQuietProcessesAreForgotten()
        {
            var tally = Tally();
            long last = Present(tally, Game, FrameSource.Dxgi, Chain, 10_000, 61, 16);
            tally.Prune(last + 19_000);
            Assert.Equal(60, tally.FramesOf(Game, last + 19_000).Count);
            tally.Prune(last + 21_000);
            Assert.Empty(tally.FramesOf(Game, last + 21_000));
            // The stream itself is gone: the next present starts it again rather than making a 21-second frame.
            tally.Add(Game, FrameSource.Dxgi, Chain, last + 21_000);
            Assert.Empty(tally.FramesOf(Game, last + 21_000));
        }

        [Fact]
        public void AtMost2000FramesAreKeptPerStream()
        {
            var tally = Tally();
            long now = Present(tally, Game, FrameSource.Kernel, 0, 10_000, 2_500, 4);
            Assert.Equal(FrameTally.MaxFrames, tally.FramesOf(Game, now).Count);
        }

        [Fact]
        public void KernelPresentsAreOneStreamWhateverTheChain()
        {
            var tally = Tally();
            tally.Add(Game, FrameSource.Kernel, 1, 10_000);
            tally.Add(Game, FrameSource.Kernel, 2, 10_016);
            tally.Add(Game, FrameSource.Kernel, 3, 10_032);
            Assert.Equal(new double[] { 16, 16 }, tally.FramesOf(Game, 10_032));
        }
    }
}
