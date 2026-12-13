using Scarlett.Services.Power;
using System;
using System.Collections.Generic;
using System.Threading.Tasks;

namespace Scarlett.Services.Devices
{
    /// <summary>
    /// The Ally's video memory, through ASUS's ACPI interface (<see cref="AsusVideoMemory"/> decodes it): the newer
    /// setting, whose sizes the firmware lists, where it answers; otherwise the older one with its fixed sizes; neither,
    /// and the device doesn't have it. UI thread: each read is one or two calls to the driver, and a write finishes before
    /// <see cref="Set"/> returns.
    /// </summary>
    internal sealed class AllyGraphicsMemory : IGraphicsMemory
    {
        private enum Source { NotAsked, None, Listed, Fixed }

        private Source _source = Source.NotAsked;
        private AsusVideoMemory.ListedSizes? _listed;
        private IReadOnlyList<long> _choices = Array.Empty<long>();
        private long? _stored;
        /// <summary>The last read as logged, so a read that found the same is not logged again.</summary>
        private string? _logged;

        public bool Available
        {
            get
            {
                if (_source == Source.NotAsked) Refresh();
                return _source is Source.Listed or Source.Fixed;
            }
        }

        public IReadOnlyList<long> ChoicesMb => Available ? _choices : Array.Empty<long>();

        public long? StoredMb => Available ? _stored : null;

        /// <summary>Every read is done on the calling thread: nothing to say afterwards.</summary>
        public event Action? Changed { add { } remove { } }

        public void Refresh()
        {
            // The firmware said it has neither setting: that doesn't change.
            if (_source == Source.None) return;
            // A read the driver doesn't answer leaves what was read before (a first read is tried again next time).
            // The newer setting first: where it answers, the older one is never used.
            byte[]? answer = _source == Source.Fixed ? null
                : AsusAcpi.GetLong(AsusVideoMemory.ListedSetting, AsusVideoMemory.ListedReadZeroBytes, AsusVideoMemory.ListedAnswerLength);
            if (answer != null && AsusVideoMemory.DecodeListed(answer) is { } listed)
            {
                _source = Source.Listed;
                _listed = listed;
                _choices = listed.Megabytes;
                _stored = listed.StoredMegabytes;
                Log($"0x{AsusVideoMemory.ListedSetting:X8} in {listed.UnitMegabytes} MB units: offers {string.Join(", ", _choices)} MB; stored {listed.Stored}"
                    + (_stored == null ? " (not one of those)" : $" = {_stored} MB"));
                return;
            }
            if (_source == Source.Listed) return;
            if (AsusAcpi.Get(AsusVideoMemory.FixedSetting) is not int read) return;
            var (present, code) = AsusVideoMemory.DecodeFixed(read);
            if (!present)
            {
                _source = Source.None;
                _choices = Array.Empty<long>();
                _stored = null;
                Log($"no video memory setting (0x{AsusVideoMemory.FixedSetting:X8} read 0x{read:X})");
                return;
            }
            _source = Source.Fixed;
            _listed = null;
            _choices = AsusVideoMemory.FixedMegabytes;
            _stored = AsusVideoMemory.FixedMegabytesFor(code);
            Log($"0x{AsusVideoMemory.FixedSetting:X8}: stored 0x{code:X}" + (_stored == null ? " (not a known size)" : $" = {_stored} MB"));
        }

        public Task<bool> Set(long megabytes) => Task.FromResult(SetNow(megabytes));

        private bool SetNow(long megabytes)
        {
            // Checked against what the firmware offers when asked again now, never against an older read.
            Refresh();
            (uint Setting, int Value)? write = _source switch
            {
                Source.Listed when _listed != null && AsusVideoMemory.ListedValueFor(_listed, megabytes) is uint value => (AsusVideoMemory.ListedSetting, (int)value),
                Source.Fixed when AsusVideoMemory.FixedCodeFor(megabytes) is int code => (AsusVideoMemory.FixedSetting, code),
                _ => null,
            };
            if (write is not { } w)
            {
                DebugLogger.Log($"[VideoMemory] {megabytes} MB not written: not one of the sizes offered");
                return false;
            }
            int? answer = AsusAcpi.Write(w.Setting, w.Value);
            Refresh();
            // Some firmware answers otherwise than 1 for a write it took: the size read back says so too.
            bool took = answer == 1 || (answer != null && _stored == megabytes);
            DebugLogger.Log($"[VideoMemory] set {megabytes} MB (0x{w.Setting:X8} = 0x{w.Value:X}) → {answer?.ToString() ?? "no answer"}, {(took ? "taken" : "not taken")}");
            return took;
        }

        private void Log(string read)
        {
            if (read == _logged) return;
            _logged = read;
            DebugLogger.Log($"[VideoMemory] {read}");
        }
    }
}
