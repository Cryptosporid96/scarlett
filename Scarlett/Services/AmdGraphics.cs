using System;
using System.Runtime.InteropServices;

namespace Scarlett.Services
{
    /// <summary>
    /// AMD driver graphics features through ADLX (amdadlx64.dll, installed with the Radeon driver):
    /// Radeon Super Resolution (RSR: the driver's FSR 1 upscaler, for any full-screen game), the FSR upscaling upgrade
    /// (shown as "FSR 4.1": games made with FSR 3.1 or newer get the driver's FSR 4 upscaler instead), AMD Fluid Motion
    /// Frames (driver frame generation), Radeon Image Sharpening and Frame Rate Target Control (the driver's frame rate
    /// limit). Calls go straight through the ADLX C vtables (layout from the ADLX SDK headers). Everything is
    /// optional: on other GPUs, or older drivers, the features report as unsupported.
    /// </summary>
    public static unsafe class AmdGraphics
    {
        public sealed record Feature(bool Supported, bool On, int Sharpness = 0, int Min = 0, int Max = 0);
        public sealed record FrameRate(bool Supported, bool On, int Fps = 0, int Min = 0, int Max = 0);
        public sealed record Snapshot(Feature Rsr, Feature Fsr4, Feature FrameGen, Feature Sharpening, FrameRate FrameLimit);

        private static readonly Feature None = new(false, false);
        private static readonly FrameRate NoLimit = new(false, false);
        private static readonly object Gate = new();
        private static IntPtr _system;
        private static bool _tried;
        private static Snapshot? _cached;
        private static DateTime _cachedAt;
        private static int _frameLimitSeen;

        /// <summary>
        /// The frame rate limit as last read from or written to the driver (0: off), without asking the driver again:
        /// for a check that runs often (FrameLimitCheck). 0 until something read it this run (a game change or a change
        /// in Scarlett writes it, the menu reads it).
        /// </summary>
        public static int FrameLimitSeen => System.Threading.Volatile.Read(ref _frameLimitSeen);

        [StructLayout(LayoutKind.Sequential)] private struct IntRange { public int Min, Max, Step; }

        // ADLX_SUCCEEDED: OK, ALREADY_ENABLED, ALREADY_INITIALIZED
        private static bool Ok(int r) => r is 0 or 1 or 2;
        private static void** Vtbl(IntPtr obj) => *(void***)obj;
        private static void Release(IntPtr obj) { if (obj != IntPtr.Zero) ((delegate* unmanaged<IntPtr, int>)Vtbl(obj)[1])(obj); }

        /// <summary>Current state, at most 5 seconds old (the widget asks every second).</summary>
        public static Snapshot Read()
        {
            lock (Gate)
            {
                if (_cached != null && DateTime.UtcNow - _cachedAt < TimeSpan.FromSeconds(5)) return _cached;
                _cached = new Snapshot(Rsr(null, null), Fsr4(null), FrameGen(null), Sharpening(null, null), FrameRateTarget(null, null));
                _cachedAt = DateTime.UtcNow;
                return _shown = _cached;
            }
        }

        // The last state read, for Shown: kept through changes (a change clears _cached only).
        private static volatile Snapshot? _shown;
        private static readonly Snapshot Unknown = new(None, None, None, None, NoLimit);

        /// <summary>
        /// The state to show on the UI thread (menu tiles and rows): <see cref="Read"/>, except while another thread holds
        /// the driver for a change (a game preset written on its worker, a frame rate limit), when it is the last state
        /// read rather than a wait on that change. Its end is shown by what follows it (GamePresets.Changed,
        /// <see cref="Changed"/>). Not for deciding a change: that reads with <see cref="Read"/>.
        /// </summary>
        public static Snapshot Shown()
        {
            if (!System.Threading.Monitor.TryEnter(Gate)) return _shown ?? Unknown;
            try { return Read(); }
            finally { System.Threading.Monitor.Exit(Gate); }
        }

        /// <summary>
        /// The last state read (by <see cref="Read"/> or <see cref="Shown"/>, on any thread), however old, without asking
        /// the driver or waiting on it; with nothing read yet this run, every feature unsupported. For what is drawn again
        /// on every press and must never wait on ADLX (the game page's Performance strip, the Game preset editor as it
        /// opens): the background read of the summaries (GamePresets.SeenForSummary, again every 10 s while they are
        /// drawn) keeps it fresh and says when its first read is in (GamePresets.Changed). Not for deciding a change:
        /// that reads with <see cref="Read"/>.
        /// </summary>
        public static Snapshot LastShown => _shown ?? Unknown;

        public static string? SetRsr(bool? on, int? sharpness) => Change(() => Rsr(on, sharpness).Supported, "RSR");
        public static string? SetFsr4(bool on) => Change(() => Fsr4(on).Supported, "FSR 4.1");
        public static string? SetFrameGen(bool on) => Change(() => FrameGen(on).Supported, "frame generation");
        public static string? SetSharpening(bool? on, int? sharpness) => Change(() => Sharpening(on, sharpness).Supported, "image sharpening");
        /// <summary>Off (on = false) keeps the driver's last value for the next time it's turned on.</summary>
        /// <remarks>A refused write isn't reported: the limit is applied on its own at every game switch (FrameLimit), not only when asked.</remarks>
        public static string? SetFrameLimit(bool? on, int? fps) => Change(() => FrameRateTarget(on, fps).Supported, "a frame rate limit", reportRefused: false);

        /// <summary>
        /// Set while a change is applied when the driver turns a write down (ADLX_FAIL and the like): the feature reports
        /// as supported but the driver won't change it. Seen 2026-12-11 on the Legion Go 2 (driver 32.0.23033.5002): AFMF
        /// reads supported and off, SetEnabled(true) answers ADLX_FAIL from any process, nothing that conflicts is on.
        /// </summary>
        private static bool _refused;

        /// <summary>AMD Software is being started for changes the driver turned down (<see cref="RetryWithAmdSoftware"/>).</summary>
        public static event Action<string>? AmdSoftwareStarting;

        /// <summary>A change retried once AMD Software was started: its name, and the error if it still didn't take.</summary>
        public static event Action<string, string?>? Retried;

        /// <summary>The driver's values may have changed outside a Set call (a retry): menus showing them read again.</summary>
        public static event Action? Changed;

        // Changes waiting for AMD Software to start, by name: the newest of each is tried again.
        private static readonly System.Collections.Generic.Dictionary<string, (Func<bool> Apply, bool Report)> Waiting = new();
        private static bool _starting;
        private static DateTime _startFailedAt = DateTime.MinValue;
        private static readonly TimeSpan StartBackoff = TimeSpan.FromMinutes(10);

        private static string? Change(Func<bool> apply, string name, bool reportRefused = true)
        {
            lock (Gate)
            {
                _refused = false;
                bool supported = apply();
                _cached = null;
                if (!supported) return $"This device's graphics driver doesn't support {name}";
                if (!_refused) return null;
                // Some drivers only take the change through AMD Software's service (the Legion Go 2's): started without a
                // window, the change is tried once more in the background, and Retried says how it went.
                if (RetryWithAmdSoftware(apply, name, reportRefused)) return null;
                return reportRefused ? Refused(name) : null;
            }
        }

        private static string Refused(string name) => $"The graphics driver didn't change {name}. Try it in AMD Software.";

        /// <summary>Under <see cref="Gate"/>. True when the change will be tried again once AMD Software runs.</summary>
        private static bool RetryWithAmdSoftware(Func<bool> apply, string name, bool report)
        {
            if (_starting) { Waiting[name] = (apply, report); return true; }
            if (AmdSoftware.ServiceRunning)
            {
                DebugLogger.Log($"[AMD] {name} turned down with AMD Software's service running");
                return false;
            }
            if (DateTime.UtcNow - _startFailedAt < StartBackoff) return false; // it didn't start a moment ago: not again yet
            if (AmdSoftware.Installed(out _) == AmdSoftware.Install.None)
            {
                DebugLogger.Log($"[AMD] {name} turned down; AMD Software isn't installed to start");
                return false;
            }
            DebugLogger.Log($"[AMD] {name} turned down without AMD Software's service: starting it");
            Waiting[name] = (apply, report);
            _starting = true;
            if (report) AmdSoftwareStarting?.Invoke(name);
            System.Threading.Tasks.Task.Run(() =>
            {
                bool up = false;
                try { up = AmdSoftware.StartQuietly(); }
                catch (Exception ex) { DebugLogger.Log($"[AMD] starting AMD Software: {ex.Message}"); }
                var results = new System.Collections.Generic.List<(string Name, string? Error)>();
                lock (Gate)
                {
                    if (!up) _startFailedAt = DateTime.UtcNow;
                    foreach (var (what, (again, shown)) in Waiting)
                    {
                        string? error = Refused(what);
                        if (up)
                        {
                            _refused = false;
                            bool supported = again();
                            error = !supported ? $"This device's graphics driver doesn't support {what}" : _refused ? Refused(what) : null;
                            DebugLogger.Log($"[AMD] {what} again with AMD Software running: {(error == null ? "taken" : "turned down")}");
                        }
                        if (shown) results.Add((what, error));
                    }
                    Waiting.Clear();
                    _starting = false;
                    _cached = null;
                }
                foreach (var (what, error) in results) Retried?.Invoke(what, error);
                Changed?.Invoke();
            });
            return true;
        }

        // ── ADLX ────────────────────────────────────────────────────────

        private static bool Init()
        {
            if (_system != IntPtr.Zero) return true;
            // A safe start (SafeStart): ADLX isn't loaded, so every feature reads as unsupported this run.
            if (_tried || SafeStart.Active) return false;
            _tried = true;
            try
            {
                if (!NativeLibrary.TryLoad("amdadlx64.dll", typeof(AmdGraphics).Assembly, DllImportSearchPath.System32, out var module))
                {
                    DebugLogger.Log("[AMD] ADLX not installed");
                    return false;
                }
                var query = (delegate* unmanaged<ulong*, int>)NativeLibrary.GetExport(module, "ADLXQueryFullVersion");
                var init = (delegate* unmanaged<ulong, IntPtr*, int>)NativeLibrary.GetExport(module, "ADLXInitialize");
                ulong version;
                int r = query(&version);
                if (!Ok(r)) { DebugLogger.Log($"[AMD] ADLX version query failed ({r})"); return false; }
                IntPtr system;
                r = init(version, &system); // the driver's own version, so older drivers accept it
                if (!Ok(r) || system == IntPtr.Zero) { DebugLogger.Log($"[AMD] ADLX init failed ({r})"); return false; }
                _system = system;
                DebugLogger.Log($"[AMD] ADLX {version >> 48}.{(version >> 32) & 0xFFFF}.{(version >> 16) & 0xFFFF} ready");
                return true;
            }
            catch (Exception ex)
            {
                DebugLogger.Log($"[AMD] ADLX unavailable: {ex.Message}");
                return false;
            }
        }

        /// <summary>IADLXSystem::Get3DSettingsServices (vtable slot 7). Release the result.</summary>
        private static IntPtr Services()
        {
            if (!Init()) return IntPtr.Zero;
            IntPtr svc;
            return Ok(((delegate* unmanaged<IntPtr, IntPtr*, int>)Vtbl(_system)[7])(_system, &svc)) ? svc : IntPtr.Zero;
        }

        /// <summary>Radeon Super Resolution: services slot 14; IsSupported 3, IsEnabled 4, SetEnabled 5, range 6, get 7, set 8.</summary>
        private static Feature Rsr(bool? on, int? sharpness)
        {
            IntPtr svc = Services(), rsr = IntPtr.Zero;
            try
            {
                if (svc == IntPtr.Zero || !Ok(((delegate* unmanaged<IntPtr, IntPtr*, int>)Vtbl(svc)[14])(svc, &rsr)) || rsr == IntPtr.Zero) return None;
                var v = Vtbl(rsr);
                byte supported = 0, enabled = 0;
                ((delegate* unmanaged<IntPtr, byte*, int>)v[3])(rsr, &supported);
                if (supported == 0) return None;
                if (on is bool o) Log("RSR", ((delegate* unmanaged<IntPtr, byte, int>)v[5])(rsr, (byte)(o ? 1 : 0)));
                IntRange range;
                ((delegate* unmanaged<IntPtr, IntRange*, int>)v[6])(rsr, &range);
                if (sharpness is int s) Log("RSR sharpness", ((delegate* unmanaged<IntPtr, int, int>)v[8])(rsr, Math.Clamp(s, range.Min, range.Max)));
                int sharp = 0;
                ((delegate* unmanaged<IntPtr, byte*, int>)v[4])(rsr, &enabled);
                ((delegate* unmanaged<IntPtr, int*, int>)v[7])(rsr, &sharp);
                return new Feature(true, enabled != 0, sharp, range.Min, range.Max);
            }
            catch (Exception ex) { DebugLogger.Log($"[AMD] RSR: {ex.Message}"); return None; }
            finally { Release(rsr); Release(svc); }
        }

        /// <summary>
        /// The FSR upscaling upgrade on the first GPU (ADLX 1.5, drivers with FSR 4): IADLX3DSettingsServices3
        /// GetFidelityFXSuperResolution (slot 19); IsSupported 3, IsEnabled 4, SetEnabled 5. The driver applies it only in
        /// games made with FSR 3.1 or newer, where the game's own FSR setting is on.
        /// </summary>
        private static Feature Fsr4(bool? on)
        {
            IntPtr svc = Services(), svc3 = IntPtr.Zero, list = IntPtr.Zero, gpu = IntPtr.Zero, fsr = IntPtr.Zero;
            try
            {
                if (svc == IntPtr.Zero) return None;
                // Older drivers don't have the third services interface: FSR 4.1 is then unsupported.
                fixed (char* iid = "IADLX3DSettingsServices3")
                    if (!Ok(((delegate* unmanaged<IntPtr, char*, IntPtr*, int>)Vtbl(svc)[2])(svc, iid, &svc3)) || svc3 == IntPtr.Zero) return None;
                if (!Ok(((delegate* unmanaged<IntPtr, IntPtr*, int>)Vtbl(_system)[1])(_system, &list)) || list == IntPtr.Zero) return None;
                if (((delegate* unmanaged<IntPtr, uint>)Vtbl(list)[3])(list) == 0) return None;
                if (!Ok(((delegate* unmanaged<IntPtr, uint, IntPtr*, int>)Vtbl(list)[11])(list, 0, &gpu)) || gpu == IntPtr.Zero) return None;
                if (!Ok(((delegate* unmanaged<IntPtr, IntPtr, IntPtr*, int>)Vtbl(svc3)[19])(svc3, gpu, &fsr)) || fsr == IntPtr.Zero) return None;
                var v = Vtbl(fsr);
                byte supported = 0, enabled = 0;
                ((delegate* unmanaged<IntPtr, byte*, int>)v[3])(fsr, &supported);
                if (supported == 0) return None;
                if (on is bool o) Log("FSR 4.1", ((delegate* unmanaged<IntPtr, byte, int>)v[5])(fsr, (byte)(o ? 1 : 0)));
                ((delegate* unmanaged<IntPtr, byte*, int>)v[4])(fsr, &enabled);
                return new Feature(true, enabled != 0);
            }
            catch (Exception ex) { DebugLogger.Log($"[AMD] FSR 4.1: {ex.Message}"); return None; }
            finally { Release(fsr); Release(gpu); Release(list); Release(svc3); Release(svc); }
        }

        /// <summary>Fluid Motion Frames: IADLX3DSettingsServices1 slot 17; IsSupported 3, IsEnabled 4, SetEnabled 5.</summary>
        private static Feature FrameGen(bool? on)
        {
            IntPtr svc = Services(), svc1 = IntPtr.Zero, afmf = IntPtr.Zero;
            try
            {
                if (svc == IntPtr.Zero) return None;
                fixed (char* iid = "IADLX3DSettingsServices1")
                    if (!Ok(((delegate* unmanaged<IntPtr, char*, IntPtr*, int>)Vtbl(svc)[2])(svc, iid, &svc1)) || svc1 == IntPtr.Zero) return None;
                if (!Ok(((delegate* unmanaged<IntPtr, IntPtr*, int>)Vtbl(svc1)[17])(svc1, &afmf)) || afmf == IntPtr.Zero) return None;
                var v = Vtbl(afmf);
                byte supported = 0, enabled = 0;
                ((delegate* unmanaged<IntPtr, byte*, int>)v[3])(afmf, &supported);
                if (supported == 0) return None;
                if (on is bool o) Log("frame generation", ((delegate* unmanaged<IntPtr, byte, int>)v[5])(afmf, (byte)(o ? 1 : 0)));
                ((delegate* unmanaged<IntPtr, byte*, int>)v[4])(afmf, &enabled);
                return new Feature(true, enabled != 0);
            }
            catch (Exception ex) { DebugLogger.Log($"[AMD] frame generation: {ex.Message}"); return None; }
            finally { Release(afmf); Release(svc1); Release(svc); }
        }

        /// <summary>
        /// Radeon Image Sharpening on the first GPU: IADLXSystem::GetGPUs (1), list Size (3) / At_GPUList (11),
        /// services GetImageSharpening (6); IsSupported 3, IsEnabled 4, range 5, get 6, SetEnabled 7, set 8.
        /// </summary>
        private static Feature Sharpening(bool? on, int? sharpness)
        {
            IntPtr svc = Services(), list = IntPtr.Zero, gpu = IntPtr.Zero, ris = IntPtr.Zero;
            try
            {
                if (svc == IntPtr.Zero) return None;
                if (!Ok(((delegate* unmanaged<IntPtr, IntPtr*, int>)Vtbl(_system)[1])(_system, &list)) || list == IntPtr.Zero) return None;
                if (((delegate* unmanaged<IntPtr, uint>)Vtbl(list)[3])(list) == 0) return None;
                if (!Ok(((delegate* unmanaged<IntPtr, uint, IntPtr*, int>)Vtbl(list)[11])(list, 0, &gpu)) || gpu == IntPtr.Zero) return None;
                if (!Ok(((delegate* unmanaged<IntPtr, IntPtr, IntPtr*, int>)Vtbl(svc)[6])(svc, gpu, &ris)) || ris == IntPtr.Zero) return None;
                var v = Vtbl(ris);
                byte supported = 0, enabled = 0;
                ((delegate* unmanaged<IntPtr, byte*, int>)v[3])(ris, &supported);
                if (supported == 0) return None;
                if (on is bool o) Log("image sharpening", ((delegate* unmanaged<IntPtr, byte, int>)v[7])(ris, (byte)(o ? 1 : 0)));
                IntRange range;
                ((delegate* unmanaged<IntPtr, IntRange*, int>)v[5])(ris, &range);
                if (sharpness is int s) Log("sharpening amount", ((delegate* unmanaged<IntPtr, int, int>)v[8])(ris, Math.Clamp(s, range.Min, range.Max)));
                int sharp = 0;
                ((delegate* unmanaged<IntPtr, byte*, int>)v[4])(ris, &enabled);
                ((delegate* unmanaged<IntPtr, int*, int>)v[6])(ris, &sharp);
                return new Feature(true, enabled != 0, sharp, range.Min, range.Max);
            }
            catch (Exception ex) { DebugLogger.Log($"[AMD] image sharpening: {ex.Message}"); return None; }
            finally { Release(ris); Release(gpu); Release(list); Release(svc); }
        }

        /// <summary>
        /// Frame Rate Target Control on the first GPU: services GetFrameRateTargetControl (9); IsSupported 3, IsEnabled 4,
        /// range 5, get 6, SetEnabled 7, set 8. The limit is written before it's switched on, so turning it on never
        /// applies the driver's previous value first.
        /// </summary>
        private static FrameRate FrameRateTarget(bool? on, int? fps)
        {
            IntPtr svc = Services(), list = IntPtr.Zero, gpu = IntPtr.Zero, frtc = IntPtr.Zero;
            try
            {
                if (svc == IntPtr.Zero) return NoLimit;
                if (!Ok(((delegate* unmanaged<IntPtr, IntPtr*, int>)Vtbl(_system)[1])(_system, &list)) || list == IntPtr.Zero) return NoLimit;
                if (((delegate* unmanaged<IntPtr, uint>)Vtbl(list)[3])(list) == 0) return NoLimit;
                if (!Ok(((delegate* unmanaged<IntPtr, uint, IntPtr*, int>)Vtbl(list)[11])(list, 0, &gpu)) || gpu == IntPtr.Zero) return NoLimit;
                if (!Ok(((delegate* unmanaged<IntPtr, IntPtr, IntPtr*, int>)Vtbl(svc)[9])(svc, gpu, &frtc)) || frtc == IntPtr.Zero) return NoLimit;
                var v = Vtbl(frtc);
                byte supported = 0, enabled = 0;
                ((delegate* unmanaged<IntPtr, byte*, int>)v[3])(frtc, &supported);
                if (supported == 0) return NoLimit;
                IntRange range;
                ((delegate* unmanaged<IntPtr, IntRange*, int>)v[5])(frtc, &range);
                if (fps is int f && f > 0)
                    Log("frame rate limit", ((delegate* unmanaged<IntPtr, int, int>)v[8])(frtc, range.Max >= range.Min && range.Max > 0 ? Math.Clamp(f, range.Min, range.Max) : f));
                if (on is bool o) Log("frame rate limit " + (o ? "on" : "off"), ((delegate* unmanaged<IntPtr, byte, int>)v[7])(frtc, (byte)(o ? 1 : 0)));
                int current = 0;
                ((delegate* unmanaged<IntPtr, byte*, int>)v[4])(frtc, &enabled);
                ((delegate* unmanaged<IntPtr, int*, int>)v[6])(frtc, &current);
                System.Threading.Volatile.Write(ref _frameLimitSeen, enabled != 0 ? current : 0);
                return new FrameRate(true, enabled != 0, current, range.Min, range.Max);
            }
            catch (Exception ex) { DebugLogger.Log($"[AMD] frame rate limit: {ex.Message}"); return NoLimit; }
            finally { Release(frtc); Release(gpu); Release(list); Release(svc); }
        }

        private static void Log(string what, int result)
        {
            if (!Ok(result)) _refused = true;
            DebugLogger.Log(Ok(result) ? $"[AMD] {what} set" : $"[AMD] setting {what} failed ({result})");
        }
    }
}
