using Microsoft.UI.Dispatching;
using Microsoft.Windows.AppLifecycle;
using Scarlett.Extensions;
using Scarlett.Models;
using Scarlett.Services;
using System;
using System.Threading;
using Windows.ApplicationModel.Activation;

namespace Scarlett
{
    /// <summary>
    /// Entry point. Keeps Scarlett to a single instance: a second launch (Game Bar's Home or Library
    /// button, a scarlett:// link, Windows relaunching the home app) is handed to the running instance.
    /// </summary>
    public static class Program
    {
        private const string InstanceKey = "Scarlett";

        [STAThread]
        public static int Main(string[] args)
        {
            // The power button daemon is this executable with a flag: no WinUI, no single-instance key.
            if (Services.Sleep.PowerButtonDaemon.IsDaemonLaunch(args)) return Services.Sleep.PowerButtonDaemon.Run(args);
            WinRT.ComWrappersSupport.InitializeComWrappers();
            AppLanguage.Capture();

            var activation = AppInstance.GetCurrent().GetActivatedEventArgs();
            // --safe-mode before anything that depends on the theme (docs/theme-packages.md, section 6): on the command
            // line or in the arguments a restart passes (App.RestartApp).
            var arguments = StartArguments.Parse(args, LaunchArguments(activation));
            if (arguments.SafeMode) ActiveTheme.UseSafeMode();
            DevPreview.Load();

            if (activation.Kind == ExtendedActivationKind.StartupTask && !DeviceProfile.IsLivingRoom) return 0;
            var request = Request.From(activation);
            DebugLogger.Log($"=== Start: {activation.Kind}, tab={request.Tab ?? "-"}, link={request.FromLink}{(arguments.SafeMode ? ", safe mode" : "")}" +
                $"{(request.ThemeFile != null ? ", package file" : "")} ===");

            var primary = AppInstance.FindOrRegisterForKey(InstanceKey);
            if (!primary.IsCurrent)
            {
                try
                {
                    // Never wait forever: if the running instance is shutting down, the redirect never completes.
                    if (!primary.RedirectActivationToAsync(activation).AsTask().Wait(TimeSpan.FromSeconds(5)))
                        DebugLogger.Log("Redirect to the running instance timed out");
                }
                catch (Exception ex)
                {
                    DebugLogger.Log($"Redirect to the running instance failed: {ex.Message}");
                }
                Environment.Exit(0);
            }

            // The run marker, and whether the runs before ended uncleanly behind the same game: before anything else
            // starts, so the services below already know whether this is a safe start (Services.SafeStart).
            SafeStart.Begin();

            primary.Activated += (_, redirected) =>
            {
                var r = Request.From(redirected);
                bool safeMode = StartArguments.Parse(null, LaunchArguments(redirected)).SafeMode;
                DebugLogger.Log($"Redirected: {redirected.Kind}, tab={r.Tab ?? "-"}, link={r.FromLink}{(safeMode ? ", safe mode" : "")}{(r.ThemeFile != null ? ", package file" : "")}");
                if (safeMode) App.RestartInSafeModeFromRedirect();
                else if (r.ThemeFile != null) App.OpenThemeFileFromRedirect(r.ThemeFile);
                else if (r.FromLink) App.ShowFromLink();
                else App.ShowTabFromRedirect(r.Tab ?? "home");
            };

            App.StartTab = request.Tab;
            // Scarlett started by opening a theme file: the Themes page gets it once it listens.
            if (request.ThemeFile != null) ActiveTheme.OfferImport(request.ThemeFile);
            Microsoft.UI.Xaml.Application.Start(startup =>
            {
                SynchronizationContext.SetSynchronizationContext(
                    new DispatcherQueueSynchronizationContext(DispatcherQueue.GetForCurrentThread()));
                // Safe mode, like a link, opens Scarlett where it is: a switch to Xbox mode would start it again without the switch.
                new App(openedFromLink: request.FromLink || arguments.SafeMode);
            });

            SafeStart.EndRun("the app ended");
            Environment.Exit(0);
            return 0;
        }

        /// <summary>The arguments a plain launch or a restart carries (one string), or null for any other activation.</summary>
        private static string? LaunchArguments(AppActivationArguments activation)
        {
            try
            {
                return activation.Kind == ExtendedActivationKind.Launch && activation.Data is ILaunchActivatedEventArgs launch ? launch.Arguments : null;
            }
            catch (Exception ex)
            {
                DebugLogger.Log($"Launch arguments not read: {ex.Message}");
                return null;
            }
        }

        /// <summary>
        /// What a launch asks for: a tab to open, whether it came from a scarlett:// link, and a theme or plugin file
        /// opened from File Explorer (which opens Scarlett where it is, as a link does).
        /// </summary>
        private readonly record struct Request(string? Tab, bool FromLink, string? ThemeFile = null)
        {
            public static Request From(AppActivationArguments activation)
            {
                if (activation.Kind == ExtendedActivationKind.File && activation.Data is IFileActivatedEventArgs file)
                {
                    string? path = null;
                    try
                    {
                        foreach (var item in file.Files)
                            if (StartArguments.IsPackageFile(item.Path)) { path = item.Path; break; }
                    }
                    catch (Exception ex) { DebugLogger.Log($"Opened file not read: {ex.Message}"); }
                    if (path == null) DebugLogger.Log("Opened with a file that isn't a theme or plugin package");
                    return new Request(null, FromLink: true, path);
                }
                if (activation.Kind != ExtendedActivationKind.Protocol || activation.Data is not IProtocolActivatedEventArgs protocol)
                    return default;

                var uri = protocol.Uri;
                if (uri.Scheme.Equals("scarlett", StringComparison.OrdinalIgnoreCase))
                    return new Request(null, FromLink: true);

                // Game Bar's Home and Library buttons.
                if (uri.Scheme.Equals("windows.gaming", StringComparison.OrdinalIgnoreCase))
                {
                    string page = uri.AbsolutePath.Trim('/').ToLowerInvariant();
                    if (page is "home" or "library") return new Request(page, false);
                }

                DebugLogger.Log($"Unhandled launch link: {uri}");
                return default;
            }
        }
    }
}
