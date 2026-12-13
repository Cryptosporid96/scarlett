using Microsoft.UI.Dispatching;
using Scarlett.Services.Devices;
using System;

namespace Scarlett.Services
{
    /// <summary>
    /// Keeps the controller's own back button mappings (Devices.IBackButtonRemap) in step with the device button maps:
    /// for the map context the buttons follow (the same one their presses are run in, given by MainWindow), each button
    /// that can be a controller button gets its press's controller button, or disabled (BackButtonRemap.Wanted). Looked
    /// at again when the window in front changes and when the settings are saved; the device's capability writes only
    /// what changed, and itself writes again when the controller comes back or Scarlett takes control, and clears its
    /// mappings when Scarlett hands the device back. Outside games the Global map applies, as for every device button,
    /// so a back button set to A there is A in Scarlett's own screens too. UI thread, apart from <see cref="Soon"/>.
    /// </summary>
    internal static class BackButtonRemapApplier
    {
        private static DispatcherQueue? _dispatcher;
        private static Func<string?>? _context;
        private static IBackButtonRemap? _remap;
        private static DeviceButtonFamily _family;
        private static volatile bool _pending;

        /// <summary>Once, at start, on the UI thread: nothing on a device whose controller can't send its back buttons as controller buttons.</summary>
        public static void Start(DispatcherQueue dispatcher, Func<string?> context)
        {
            // A safe start (SafeStart): the controller keeps the mappings the run before wrote, as the Ally's chip does.
            if (_remap != null || SafeStart.Active) return;
            if (ControllerMap.DeviceFamily is not { } family || DeviceButtons.RemappableOn(family).Count == 0) return;
            if (Handheld.Current.ControllerConfig?.BackButtons is not { } remap) return;
            _dispatcher = dispatcher;
            _context = context;
            _family = family;
            _remap = remap;
            remap.Start();
            ForegroundMonitor.Changed += Evaluate;
            SettingsStore.Changed += Soon;
            Evaluate();
        }

        /// <summary>From any thread: look again on the UI thread, once for a burst of calls.</summary>
        private static void Soon()
        {
            if (_pending || _dispatcher == null) return;
            _pending = true;
            if (!_dispatcher.TryEnqueue(() => { _pending = false; Evaluate(); })) _pending = false;
        }

        private static void Evaluate()
        {
            if (_remap == null || _context == null) return;
            try { _remap.Apply(BackButtonRemap.Wanted(SettingsStore.Data.DeviceButtons, _family, _context())); }
            catch (Exception ex) { DebugLogger.Log($"[Input] back buttons as controller buttons: {ex.Message}"); }
        }
    }
}
