using Scarlett.Services;
using System;
using System.Collections.Generic;
using System.Threading;

namespace Scarlett.Surfaces
{
    /// <summary>
    /// Everything one shell page holds on to outside itself (docs/theme-packages.md, section 3): its subscriptions to
    /// static events and to the session's feeds, its timers and watchers, and the static callbacks it set. The page and
    /// every surface it makes subscribe through here (<see cref="On"/>), so tearing the page down for a live rebuild
    /// releases all of them at once, in the reverse order they were taken, and none can be missed. Free of WinUI, so the
    /// tests run it as the app does.
    /// </summary>
    internal sealed class ShellLifetime : IDisposable
    {
        private readonly List<(string Name, Action Release)> _held = new();
        private bool _disposed;

        // What every lifetime still open holds, for the Debug check that a rebuild gives back what the old page took.
        private static int _alive;

        /// <summary>How many releases the lifetimes not yet disposed hold between them.</summary>
        public static int Alive => Volatile.Read(ref _alive);

        /// <summary>How many releases this lifetime holds.</summary>
        public int Held => _held.Count;

        /// <summary>Whether <see cref="Dispose"/> has run: nothing more is taken.</summary>
        public bool Disposed => _disposed;

        /// <summary>
        /// Subscribes now with <paramref name="subscribe"/> and keeps <paramref name="unsubscribe"/> for the teardown. A
        /// lifetime already disposed subscribes nothing (a late callback of a page that is gone). <paramref name="name"/>
        /// names it in the log when its release fails.
        /// </summary>
        public void On(Action subscribe, Action unsubscribe, string name = "")
        {
            if (_disposed)
            {
                DebugLogger.Log($"[Shell] a subscription after the page was torn down was refused{(name.Length > 0 ? ": " + name : "")}");
                return;
            }
            subscribe();
            Keep(name, unsubscribe);
        }

        /// <summary>Disposes <paramref name="item"/> at the teardown (a bus subscription, a watcher); returns it. Disposed at once when the lifetime is.</summary>
        public T Add<T>(T item, string name = "") where T : IDisposable
        {
            if (_disposed) item.Dispose();
            else Keep(name, item.Dispose);
            return item;
        }

        /// <summary>Runs <paramref name="release"/> at the teardown: a timer stopped, a static callback set back. At once when the lifetime is disposed already.</summary>
        public void Defer(Action release, string name = "")
        {
            if (_disposed) release();
            else Keep(name, release);
        }

        private void Keep(string name, Action release)
        {
            _held.Add((name, release));
            Interlocked.Increment(ref _alive);
        }

        /// <summary>
        /// Releases everything, the last taken first, each on its own: one that throws is logged and the others still
        /// run. Returns how many failed. Safe to call twice.
        /// </summary>
        public int Release()
        {
            if (_disposed) return 0;
            _disposed = true;
            int failed = 0;
            for (int i = _held.Count - 1; i >= 0; i--)
            {
                var (name, release) = _held[i];
                try { release(); }
                catch (Exception ex)
                {
                    failed++;
                    DebugLogger.Log($"[Shell] releasing {(name.Length > 0 ? name : "a subscription")} failed: {ex.Message}");
                }
                Interlocked.Decrement(ref _alive);
            }
            _held.Clear();
            return failed;
        }

        public void Dispose() => Release();
    }
}
