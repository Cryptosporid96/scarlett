using Scarlett.Services.Power;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;

namespace Scarlett.Services.Devices
{
    /// <summary>
    /// A Legion Go's video memory, the BIOS's UMA frame buffer size, set the way Legion Space sets it
    /// (<see cref="LegionVideoMemory"/>): the sizes are the BIOS's own list (512 MB to 24 GB on a Go 2, no Auto), the value
    /// stored is an index into it. Offered on any Legion whose firmware has the setting (the list's row is there and the
    /// stored index reads), whatever the model. The firmware only lets an administrator call it, so this goes through the
    /// helper (<see cref="LegionLink"/>, on its queue, off the UI thread), and only while Scarlett controls the device and
    /// its helper takes "vram" (protocol <see cref="LegionHelperProtocol.VideoMemoryVersion"/>; an older one is renewed by
    /// choosing Scarlett again under Performance control). Reads are kept and refreshed in the background: Settings
    /// follows <see cref="Changed"/>. A size applies at the next start; the restart is Settings' to offer.
    /// </summary>
    internal sealed class LegionGraphicsMemory : IGraphicsMemory
    {
        private readonly object _gate = new();
        private IReadOnlyList<long> _choices = Array.Empty<long>();
        private long? _stored;
        /// <summary>
        /// A size written this run that the firmware took but doesn't read back yet (it may only show the new index after
        /// the restart that applies it): shown as stored until then, so the row ticks what will apply.
        /// </summary>
        private long? _pending;
        /// <summary>The last answer gave the sizes and the stored index: the firmware has the setting.</summary>
        private bool _known;
        /// <summary>
        /// The firmware was asked and gave no sizes (an error, no answer, or no such setting) while none had been read: on a
        /// model known to have the setting the row shows greyed saying so, rather than not at all.
        /// </summary>
        private bool _unreadable;
        private int _reading;
        /// <summary>The last read as logged, so a read that found the same is not logged again.</summary>
        private string? _logged;

        /// <summary>
        /// The model's BIOS is known to have the setting (traced on a Go 2): until the firmware can be asked, the row shows
        /// there, blocked, saying what it needs. Other models show it only once their firmware answers with the list.
        /// </summary>
        private readonly bool _knownToHave;

        internal LegionGraphicsMemory(LegionModel model)
        {
            _knownToHave = model.Id == "legion-go-2";
            // Read as soon as the firmware can be asked, so the row is there when Settings opens.
            LegionLink.Reachable += Refresh;
        }

        public event Action? Changed;

        /// <summary>
        /// Requests can be made now: Scarlett controls the device (Legion Space sets it otherwise), the firmware is reached
        /// directly or through a helper that takes "vram", and this isn't a preview.
        /// </summary>
        private static bool Usable => PowerService.ScarlettControl && LegionLink.Kind != LegionLinkKind.Preview
            && LegionLink.UnavailableReasonKeyFor(LegionHelperProtocol.VideoMemoryVersion) == null;

        public bool Available
        {
            get
            {
                if (!Usable) return false;
                lock (_gate) return _known && _choices.Count > 0;
            }
        }

        /// <summary>
        /// On a model known to have the setting, while it can't be used: Scarlett doesn't control the device, its helper is
        /// older than the one that takes "vram" (choosing Scarlett again under Performance control renews it), or the
        /// firmware was asked and gave no sizes (<see cref="LegionVideoMemory.UnavailableReason"/>).
        /// </summary>
        public string? UnavailableReasonKey
        {
            get
            {
                bool unreadable;
                lock (_gate) unreadable = _unreadable;
                return LegionVideoMemory.UnavailableReason(_knownToHave, LegionLink.Kind == LegionLinkKind.Preview,
                    PowerService.ScarlettControl, LegionLink.UnavailableReasonKeyFor(LegionHelperProtocol.VideoMemoryVersion),
                    Available, unreadable);
            }
        }

        public IReadOnlyList<long> ChoicesMb
        {
            get
            {
                if (!Available) return Array.Empty<long>();
                lock (_gate) return _choices;
            }
        }

        public long? StoredMb
        {
            get
            {
                if (!Available) return null;
                lock (_gate) return _pending ?? _stored;
            }
        }

        /// <summary>Read the list and the stored index again, on the firmware queue; <see cref="Changed"/> when the answer differs.</summary>
        public void Refresh()
        {
            if (!Usable)
            {
                Log($"not asked: {(PowerService.ScarlettControl ? LegionLink.UnavailableReasonKeyFor(LegionHelperProtocol.VideoMemoryVersion) ?? LegionLink.Kind.ToString() : "Scarlett doesn't control the device")}");
                return;
            }
            if (Interlocked.Exchange(ref _reading, 1) != 0) return;
            LegionLink.Queue(() =>
            {
                try { Take(LegionLink.Call(LegionVideoMemory.Request(null))); }
                finally { Volatile.Write(ref _reading, 0); }
            });
        }

        public Task<bool> Set(long megabytes)
        {
            if (!Usable)
            {
                DebugLogger.Log($"[VideoMemory] {megabytes} MB not written: the firmware can't be asked now ({LegionLink.Kind})");
                return Task.FromResult(false);
            }
            var done = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
            LegionLink.Queue(() =>
            {
                bool took = false;
                try { took = SetNow(megabytes); }
                finally { done.TrySetResult(took); }
            });
            return done.Task;
        }

        /// <summary>
        /// On the queue: the list read again, the index of <paramref name="megabytes"/> in it written, and true when the
        /// firmware took the write (the helper's "ok"). A size that isn't in the list the firmware gives now is never written.
        /// Whether the index reads back before the restart isn't known: when it doesn't, the size is kept as pending.
        /// </summary>
        private bool SetNow(long megabytes)
        {
            string? fresh = LegionLink.Call(LegionVideoMemory.Request(null));
            Take(fresh);
            var reading = LegionVideoMemory.Parse(fresh);
            if (reading is not { Index: uint before } || LegionVideoMemory.IndexFor(reading.Megabytes, megabytes) is not int index)
            {
                DebugLogger.Log($"[VideoMemory] {megabytes} MB not written: not one of the sizes the firmware offers now ({fresh ?? "no answer"})");
                return false;
            }
            string request = LegionVideoMemory.Request(index);
            string? answer = LegionLink.Call(request);
            bool took = LegionHelperProtocol.IsOk(answer);
            bool readsBack = LegionVideoMemory.Parse(answer)?.Index == (uint)index;
            lock (_gate) if (took) _pending = readsBack ? null : megabytes;
            Take(answer);
            if (took && !readsBack) RaiseChanged();
            DebugLogger.Log($"[VideoMemory] set {megabytes} MB ('{request}', was index {before}) → {answer ?? "no answer"}, "
                + (!took ? "not taken" : readsBack ? "taken" : "taken, the old index reads back until the restart"));
            return took;
        }

        /// <summary>
        /// An answer to "vram", kept: the sizes and the size stored. The firmware saying it has no such setting means it
        /// isn't offered (on a model known to have it, the row says it couldn't be read); no answer, or one that didn't read
        /// (an error, the index not read), leaves what was read before, so a passing failure doesn't take the row away and
        /// bring it back. With nothing read before, it is marked unreadable, and the helper's answer is logged once.
        /// </summary>
        private void Take(string? answer)
        {
            var reading = LegionVideoMemory.Parse(answer);
            bool known = reading is { Index: not null, Megabytes.Count: > 0 };
            if (!known && !LegionVideoMemory.Missing(answer))
            {
                bool marked;
                lock (_gate)
                {
                    marked = !_known && !_unreadable;
                    if (!_known) _unreadable = true;
                }
                Log($"not read: {answer ?? "no answer"}");
                if (marked) RaiseChanged();
                return;
            }
            IReadOnlyList<long> choices = known ? reading!.Megabytes : Array.Empty<long>();
            long? stored = known ? LegionVideoMemory.MegabytesAt(choices, reading!.Index) : null;
            bool changed;
            lock (_gate)
            {
                changed = known != _known || _unreadable == known || stored != _stored || !choices.SequenceEqual(_choices);
                _known = known;
                _unreadable = !known;
                _choices = choices;
                _stored = stored;
            }
            Log(known
                ? $"0x{LenovoFirmware.UmaFrameBufferSize:X8}: offers {string.Join(", ", choices)} MB; stored index {reading!.Index}"
                    + (stored == null ? " (not one of those)" : $" = {stored} MB")
                : $"no video memory setting here ({answer})");
            if (changed) RaiseChanged();
        }

        private void Log(string read)
        {
            if (read == _logged) return;
            _logged = read;
            DebugLogger.Log($"[VideoMemory] {read}");
        }

        private void RaiseChanged()
        {
            try { Changed?.Invoke(); }
            catch (Exception ex) { DebugLogger.Log($"[VideoMemory] change not handled: {ex.GetType().Name} {ex.Message}"); }
        }
    }
}
