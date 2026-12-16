using Scarlett.Models;
using Scarlett.Services.Downloads;
using Scarlett.Services.Power;
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;

namespace Scarlett.Services.Library
{
    /// <summary>
    /// The Steam account a Steam game starts with (its Options → Steam account), and Settings → Library's switch. A switch
    /// closes Steam, makes the chosen account the one Steam signs in to (<see cref="SteamAccounts"/>), starts Steam quietly
    /// and waits until it is signed in to it. Only accounts saved with Remember me can be switched to: no password is
    /// asked for, read or kept. A Steam game running or in Quick Resume would end with Steam, so the screens ask first
    /// (<see cref="GameInTheWay"/>, <see cref="CloseAsync"/>). Offered only where Steam remembers two accounts or more.
    /// </summary>
    internal static class SteamAccountSwitch
    {
        private static readonly ISteamRegistry Registry = new SteamRegistry();
        private static readonly SemaphoreSlim Switching = new(1, 1);

        /// <summary>Steam's processes that hold its files while it runs (its client service is left alone).</summary>
        private static readonly string[] SteamProcesses = { "steam", "steamwebhelper", "GameOverlayUI" };

        /// <summary>
        /// The Steam that starts: the folder of the steam.exe Steam registered (SteamExe), which is the one this switch starts
        /// and whose loginusers.vdf it signs in from. Where two installs are known, SteamPath can name the other one.
        /// </summary>
        private static string? SteamRoot()
        {
            if (GameSources.SteamPath() is not string path) return null;
            var dir = Path.GetDirectoryName(SteamInstaller.SteamExe(path));
            return dir != null && File.Exists(Path.Combine(dir, "config", "loginusers.vdf")) ? dir : path;
        }

        private static string? LoginUsersPath() =>
            SteamRoot() is string steam ? Path.Combine(steam, "config", "loginusers.vdf") : null;

        /// <summary>The accounts Steam remembers on this PC; none when Steam or its file isn't there.</summary>
        public static IReadOnlyList<SteamAccount> Accounts()
        {
            if (LoginUsersPath() is not string file || !File.Exists(file)) return Array.Empty<SteamAccount>();
            try { return SteamAccounts.Parse(ReadShared(file)); }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                DebugLogger.Log($"[SteamAccount] couldn't read loginusers.vdf: {ex.Message}");
                return Array.Empty<SteamAccount>();
            }
        }

        /// <summary>
        /// There is a choice to make: Steam remembers two accounts or more. Experimental channel only
        /// (<see cref="ExperimentalFeature.SteamAccountPerGame"/>): on Stable nothing here is offered or switched, and the
        /// accounts chosen for games are kept for when it is on again.
        /// </summary>
        public static bool Offered => ExperimentalFeatures.IsOn(ExperimentalFeature.SteamAccountPerGame) && Accounts().Count >= 2;

        /// <summary>Whether a game can have its own account: a Steam game, while Steam remembers two accounts or more.</summary>
        public static bool Applies(Game g) => g.Source == GameSource.Steam && !g.IsApp && Offered;

        /// <summary>The account Steam is signed in to now, or will sign in to when it starts.</summary>
        public static SteamAccount? Current() => Current(Accounts());

        private static SteamAccount? Current(IReadOnlyList<SteamAccount> accounts) =>
            SteamAccounts.Current(accounts, SteamRunning() ? Registry.ActiveUser : 0, Registry.AutoLoginUser);

        /// <summary>The Steam ID chosen for a game; null: whichever account is signed in.</summary>
        public static string? ChosenFor(Game g) => ExperimentalFeatures.IsOn(ExperimentalFeature.SteamAccountPerGame)
            ? SettingsStore.Data.GameSteamAccounts.GetValueOrDefault(g.Key) : null;

        public static void Choose(Game g, string? steamId)
        {
            var saved = SettingsStore.Data.GameSteamAccounts;
            if (steamId != null) saved[g.Key] = steamId;
            else saved.Remove(g.Key);
            SettingsStore.Save();
        }

        /// <summary>
        /// The account Steam must be signed in to before <paramref name="g"/> starts; null when it starts as it is (no
        /// account chosen, or Steam is running and signed in to it now). Steam closed, or at its sign-in, isn't taken for
        /// signed in, whatever it is set to sign in to: the switch starts it and checks. Throws, with the reason to show,
        /// when the chosen account can't be used.
        /// </summary>
        public static SteamAccount? SwitchFor(Game g)
        {
            if (g.Source != GameSource.Steam || ChosenFor(g) is not string chosen) return null;
            var accounts = Accounts();
            var account = accounts.FirstOrDefault(a => a.SteamId == chosen)
                ?? throw new InvalidOperationException(L10n.Format("SteamAccountGone0", g.Name));
            if (!SteamAccounts.NeedsSwitch(SteamRunning(), Registry.ActiveUser, account)) return null;
            if (!account.Remembered) throw new InvalidOperationException(L10n.Format("SteamAccountNeedsRememberMe0", account.Shown));
            return account;
        }

        /// <summary>Like <see cref="SwitchFor"/>, but null where it would throw (the launch says why).</summary>
        public static SteamAccount? SwitchForOrNull(Game g)
        {
            try { return SwitchFor(g); }
            catch (InvalidOperationException) { return null; }
        }

        /// <summary>
        /// The Steam game that ends when Steam closes, other than <paramref name="except"/>: one running (in front, or
        /// started outside Scarlett) or frozen in Quick Resume. Its name, and the library's game when Scarlett knows it.
        /// </summary>
        public static (string Name, Game? Game)? GameInTheWay(Game? except = null)
        {
            bool Other(Game g) => g.Source == GameSource.Steam && g.Key != except?.Key;
            if (PowerService.ForegroundGame is Game running && Other(running)) return (running.Name, running);
            foreach (var entry in QuickResume.Games)
            {
                var game = LibraryService.Games.FirstOrDefault(x => x.Key == entry.Key);
                if (game != null && Other(game)) return (game.Name, game);
            }
            int appId = SteamWait.GameInTheWay(SteamInstaller.RunningAppId(), SteamRunning());
            if (appId == 0) return null;
            var known = LibraryService.Games.FirstOrDefault(x => x.Source == GameSource.Steam && x.SourceId == appId.ToString(System.Globalization.CultureInfo.InvariantCulture));
            if (known != null && known.Key == except?.Key) return null;
            return (known?.Name ?? L10n.Get("ASteamGame"), known);
        }

        /// <summary>
        /// Ends the game in the way right away (no save): frozen in Quick Resume, or running. Then waits a little for Steam
        /// to see it gone. False when it couldn't be ended (or Scarlett doesn't know it: the player closes it).
        /// </summary>
        public static async Task<bool> CloseAsync(Game? game)
        {
            if (game == null) return false;
            if (QuickResume.Games.FirstOrDefault(x => x.Key == game.Key) is { } entry)
            {
                if (!await QuickResume.ForceCloseSuspendedAsync(entry)) return false;
            }
            else
            {
                GameSession.ForceClose(game);
                for (int i = 0; i < 20 && GameSession.IsRunning(game); i++) await Task.Delay(250);
                if (GameSession.IsRunning(game)) return false;
            }
            for (int i = 0; i < 20 && SteamWait.GameInTheWay(SteamInstaller.RunningAppId(), SteamRunning()) != 0; i++)
                await Task.Delay(250);
            DebugLogger.Log($"[SteamAccount] closed {game.Name} to switch accounts");
            return true;
        }

        /// <summary>
        /// Signs Steam in to <paramref name="account"/>: closes Steam (asking it first, then ending it), makes the account
        /// the one Steam signs in to, starts Steam quietly and waits until it is signed in to that account. Returns only
        /// then: every other ending throws with the reason to show, so nothing is started on the wrong account. Steam at
        /// its sign-in (the account's saved sign-in is gone) or signed in to another account throws
        /// <see cref="SteamSignInNeededException"/>: the caller shows Steam's window (<see cref="ShowSteam"/>) once its own
        /// screen is out of the way.
        /// </summary>
        public static async Task SwitchAsync(SteamAccount account, CancellationToken ct = default)
        {
            await Switching.WaitAsync(ct);
            try
            {
                if (!SteamAccounts.NeedsSwitch(SteamRunning(), Registry.ActiveUser, account)) return;
                string steam = SteamRoot() ?? throw new InvalidOperationException(L10n.Get("SteamNotFound"));
                if (GameSources.SteamPath() is string path && !string.Equals(Path.GetFullPath(path).TrimEnd('\\'), Path.GetFullPath(steam).TrimEnd('\\'), StringComparison.OrdinalIgnoreCase))
                    DebugLogger.Log($"[SteamAccount] SteamPath {path} isn't the folder of SteamExe; switching the one that starts: {steam}");
                DebugLogger.Log($"[SteamAccount] switching Steam to account {account.AccountId} (Steam running: {SteamRunning()}, active user {Registry.ActiveUser})");

                for (int attempt = 1; ; attempt++)
                {
                    await CloseSteamAsync(steam, ct);
                    PointSteamAt(steam, account);
                    await Task.Delay(500, ct);
                    if (!SteamRunning()) break;
                    // Something started Steam again before the changes were in: it read the old ones. Close it and write again.
                    DebugLogger.Log($"[SteamAccount] Steam started again while switching (attempt {attempt})");
                    if (attempt == 2) throw new InvalidOperationException(L10n.Get("SteamStartedDuringSwitch"));
                }

                SteamInstaller.StartSteamSilently(steam);
                var watch = new SteamSignInWatch(account.AccountId);
                var since = Stopwatch.StartNew();
                while (true)
                {
                    await Task.Delay(500, ct);
                    uint active = Registry.ActiveUser;
                    switch (watch.Next(since.Elapsed, SteamRunning(), active))
                    {
                        case SteamSignInOutcome.SignedIn:
                            DebugLogger.Log($"[SteamAccount] Steam is signed in to account {account.AccountId} after {since.Elapsed.TotalSeconds:0} s");
                            return;
                        case SteamSignInOutcome.NeedsSignIn:
                            DebugLogger.Log($"[SteamAccount] Steam is up but not signed in after {since.Elapsed.TotalSeconds:0} s: its sign-in for account {account.AccountId} is needed");
                            throw new SteamSignInNeededException(L10n.Format("SteamNeedsSignIn0", account.Shown));
                        case SteamSignInOutcome.OtherAccount:
                            var other = Accounts().FirstOrDefault(a => a.AccountId == watch.OtherUser)?.Shown ?? L10n.Get("AnotherAccount");
                            DebugLogger.Log($"[SteamAccount] Steam signed in to account {watch.OtherUser}, not {account.AccountId}");
                            throw new SteamSignInNeededException(L10n.Format("SteamSignedInAsOther01", other, account.Shown));
                        case SteamSignInOutcome.DidNotStart:
                            DebugLogger.Log($"[SteamAccount] Steam didn't come up after {since.Elapsed.TotalSeconds:0} s");
                            throw new InvalidOperationException(L10n.Get("SteamDidntStart"));
                    }
                }
            }
            finally { Switching.Release(); }
        }

        /// <summary>
        /// Steam, closed, is set to sign in to <paramref name="account"/>: its loginusers.vdf (read again now, since Steam
        /// writes it as it exits), the registry, and ActiveUser cleared so a value left from before isn't taken for signed in.
        /// </summary>
        private static void PointSteamAt(string steam, SteamAccount account)
        {
            var file = Path.Combine(steam, "config", "loginusers.vdf");
            var before = ReadShared(file);
            var after = SteamAccounts.SignInAs(before, account.SteamId)
                ?? throw new InvalidOperationException(L10n.Format("SteamAccountForgotten0", account.Shown));
            WriteReplacing(file, before, after);
            SteamAccounts.PointRegistryAt(Registry, account);
            Registry.ForgetActiveUser();
        }

        /// <summary>
        /// Brings Steam's window (its sign-in, after <see cref="SteamSignInNeededException"/>) to the front over Scarlett,
        /// opening it when Steam shows none. Called once the loading screen or panel that asked has stepped aside.
        /// </summary>
        public static async void ShowSteam()
        {
            try
            {
                await Task.Delay(400);
                var window = await Task.Run(SteamWindow);
                if (window == IntPtr.Zero && SteamRoot() is string steam)
                {
                    // steam.exe run again while Steam is up shows its window: the sign-in, when it is waiting at one.
                    Process.Start(new ProcessStartInfo(SteamInstaller.SteamExe(steam)) { UseShellExecute = false, WorkingDirectory = steam })?.Dispose();
                    for (int i = 0; i < 20 && window == IntPtr.Zero; i++)
                    {
                        await Task.Delay(500);
                        window = await Task.Run(SteamWindow);
                    }
                }
                if (window != IntPtr.Zero) LaunchMonitor.BringToFront(window);
                DebugLogger.Log(window != IntPtr.Zero ? "[SteamAccount] brought Steam's window to the front" : "[SteamAccount] Steam showed no window to bring forward");
            }
            catch (Exception ex) { DebugLogger.Log($"[SteamAccount] couldn't show Steam: {ex.Message}"); }
        }

        /// <summary>Steam's biggest visible top-level window (its sign-in or its main window); zero when none.</summary>
        private static IntPtr SteamWindow()
        {
            var pids = new HashSet<int>();
            foreach (var name in new[] { "steam", "steamwebhelper" })
                foreach (var p in Process.GetProcessesByName(name))
                    using (p) pids.Add(p.Id);
            return pids.Count == 0 ? IntPtr.Zero : GameSession.MainWindow(pids);
        }

        /// <summary>
        /// Steam and its helpers gone: its own shutdown first, then, after 30 s, ended as account switchers do (a dialog of
        /// its own open, say). Its web helpers get a little longer, since they may still be writing. Throws when Steam
        /// stays.
        /// </summary>
        private static async Task CloseSteamAsync(string steam, CancellationToken ct)
        {
            if (!AnySteamProcess()) return;
            if (SteamRunning())
            {
                Process.Start(new ProcessStartInfo(SteamInstaller.SteamExe(steam), "-shutdown") { UseShellExecute = false, CreateNoWindow = true })?.Dispose();
                for (int i = 0; i < 60 && SteamRunning(); i++) await Task.Delay(500, ct);
            }
            for (int i = 0; i < 20 && AnySteamProcess(); i++) await Task.Delay(500, ct);
            if (AnySteamProcess())
            {
                DebugLogger.Log($"[SteamAccount] Steam didn't shut down (steam.exe running: {SteamRunning()}); ending it");
                foreach (var name in SteamProcesses)
                    foreach (var p in Process.GetProcessesByName(name))
                        using (p) { try { p.Kill(entireProcessTree: true); } catch (Exception ex) { DebugLogger.Log($"[SteamAccount] couldn't end {name}: {ex.Message}"); } }
                for (int i = 0; i < 20 && SteamRunning(); i++) await Task.Delay(500, ct);
                if (SteamRunning()) throw new InvalidOperationException(L10n.Get("SteamDidntClose"));
            }
            await Task.Delay(1000, ct); // its last files written
        }

        private static bool AnySteamProcess()
        {
            foreach (var name in SteamProcesses)
            {
                var found = Process.GetProcessesByName(name);
                foreach (var p in found) p.Dispose();
                if (found.Length > 0) return true;
            }
            return false;
        }

        private static bool SteamRunning()
        {
            var steams = Process.GetProcessesByName("steam");
            foreach (var p in steams) p.Dispose();
            return steams.Length > 0;
        }

        private static string ReadShared(string file)
        {
            using var stream = new FileStream(file, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
            using var reader = new StreamReader(stream);
            return reader.ReadToEnd();
        }

        /// <summary>The new text in place of the old, written beside it first so Steam never finds half a file; the old kept as .scarlett.bak.</summary>
        private static void WriteReplacing(string file, string before, string after)
        {
            if (before == after) return;
            var temporary = file + ".scarlett.tmp";
            File.WriteAllText(temporary, after, new System.Text.UTF8Encoding(encoderShouldEmitUTF8Identifier: false));
            File.Replace(temporary, file, file + ".scarlett.bak");
        }
    }

    /// <summary>
    /// Steam didn't sign in to the chosen account on its own: it waits at its sign-in, or took another account. Nothing was
    /// started; the message says what to do, and Steam's window is shown (<see cref="SteamAccountSwitch.ShowSteam"/>).
    /// </summary>
    internal sealed class SteamSignInNeededException(string message) : InvalidOperationException(message);
}
