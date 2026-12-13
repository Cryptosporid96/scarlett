using Microsoft.Win32;
using Scarlett.Models;
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.Runtime.InteropServices;
using System.Text;

namespace Scarlett.Services
{
    /// <summary>A button in a relayed dialog.</summary>
    public sealed record PromptButton(string Label, IntPtr Hwnd);

    /// <summary>
    /// A window from a launcher or the game that wants the player's attention while the game starts.
    /// Native Windows dialogs can be relayed (text + buttons read and clicked for the player); anything else
    /// (custom launcher UIs) has to be shown on top of the loading screen.
    /// </summary>
    /// <param name="Alert">
    /// Likely an error or a question (a dialog from the game itself, or an Xbox / Gaming Services pop-up), so the loading
    /// screen says so clearly. Otherwise it's a launcher window that has stayed up a while and may just be its normal UI.
    /// </param>
    /// <param name="Hint">For a window that's only offered (not an alert): the line shown on the loading screen.</param>
    /// <param name="Heading">For an alert Scarlett can explain itself: the card's heading in place of "… opened a window".</param>
    /// <param name="FolderLauncher">
    /// The window is the game's own launcher in its install folder (The Witcher 3's and Cyberpunk 2077's REDprelauncher),
    /// which waits for the player's Play before the game starts: the loading screen brings it to the front by itself.
    /// </param>
    public sealed record LaunchPrompt(IntPtr Hwnd, string Owner, string Title, string Text, List<PromptButton> Buttons, bool Alert = false, string? Hint = null,
        string? Heading = null, bool FolderLauncher = false)
    {
        public bool Native => Buttons.Count > 0;
    }

    /// <summary>What a launching game is doing right now.</summary>
    /// <param name="Failure">
    /// The launch failed and the loading screen should end, with this reason: an update error, or the game (or Xbox's
    /// launch screen) closing before the game's window appeared.
    /// </param>
    public sealed record LaunchStage(string Text, double Progress, IntPtr GameWindow, LaunchPrompt? Prompt, string? Failure = null);

    /// <summary>
    /// Watches a game start: store clients, intermediate launchers (e.g. Epic → Rockstar → GTA V), anti-cheat,
    /// the game process and finally the game's own window. Also spots dialogs that need the player.
    /// </summary>
    public sealed class LaunchMonitor
    {
        private static readonly (string Process, string Name)[] AntiCheats =
        {
            ("BEService", "BattlEye"), ("BEService_x64", "BattlEye"), ("EasyAntiCheat", "Easy Anti-Cheat"),
            ("EasyAntiCheat_EOS", "Easy Anti-Cheat"), ("EACLauncher", "Easy Anti-Cheat"), ("start_protected_game", "Easy Anti-Cheat"),
            ("EAAntiCheat.GameServiceLauncher", "EA anti-cheat"), ("vgc", "Vanguard"), ("Randgrid", "anti-cheat"),
        };

        /// <summary>
        /// Launchers and launcher helpers. Their windows never count as "the game is ready", and their
        /// dialogs are relayed to the player. Match is by process name, optionally with a path fragment.
        /// </summary>
        private static readonly (string Process, string? PathHint, string Name)[] Launchers =
        {
            ("steam", null, "Steam"), ("steamwebhelper", null, "Steam"),
            ("EpicGamesLauncher", null, "Epic Games"), ("EpicWebHelper", null, "Epic Games"), ("legendary", null, "Epic Games"),
            ("Launcher", "Rockstar Games", "Rockstar Games Launcher"), ("LauncherPatcher", "Rockstar Games", "Rockstar Games Launcher"),
            ("RockstarService", null, "Rockstar Games Launcher"), ("SocialClubHelper", null, "Rockstar Games Launcher"),
            ("PlayGTAV", null, "GTA V launcher"), ("PlayGTAIV", null, "GTA IV launcher"), ("PlayRDR2", null, "Red Dead Redemption 2 launcher"),
            ("EADesktop", null, "EA app"), ("EABackgroundService", null, "EA app"), ("Link2EA", null, "EA app"),
            ("upc", null, "Ubisoft Connect"), ("UbisoftConnect", null, "Ubisoft Connect"), ("UplayWebCore", null, "Ubisoft Connect"),
            ("Battle.net", null, "Battle.net"), ("GalaxyClient", null, "GOG Galaxy"),
            ("XboxPcApp", null, "Xbox app"), ("XboxPcAppCE", null, "Xbox app"), ("GameLaunchHelper", null, "Xbox"),
            ("GamingServicesUI", null, "Xbox"),
        };

        /// <summary>Always-running helpers: never shown as a launcher stage.</summary>
        private static readonly HashSet<string> BackgroundHelpers = new(StringComparer.OrdinalIgnoreCase)
        {
            "EABackgroundService", "RockstarService", "SocialClubHelper", "EpicWebHelper", "steamwebhelper",
            "UplayWebCore", "EpicOnlineServicesUserHelper", "GameLaunchHelper", "GamingServicesUI",
        };

        /// <summary>Programs in a game's folder that are not the game (anti-cheat bootstrappers, crash handlers, splash launchers).</summary>
        private static readonly string[] NotTheGame =
        {
            "start_protected_game", "EasyAntiCheat", "EACLauncher", "BEService", "UnityCrashHandler", "CrashReport", "CrashHandler",
            "Launcher", "Bootstrap", "Prerequisite", "Redist", "vcredist", "dxsetup", "UE4PrereqSetup", "PlayGTA", "PlayRDR",
        };

        /// <summary>
        /// Programs that are never part of a game, whoever started them: a browser a launcher opened to sign in, console
        /// hosts, crash reporters, store overlays. What they start isn't followed either.
        /// </summary>
        private static readonly HashSet<string> NeverTheGame = new(StringComparer.OrdinalIgnoreCase)
        {
            "explorer", "conhost", "OpenConsole", "WindowsTerminal", "WerFault", "WerMgr", "dllhost", "consent", "rundll32",
            "msedge", "msedgewebview2", "chrome", "firefox", "opera", "brave", "vivaldi", "iexplore",
            "gameoverlayui", "gameoverlayui64", "steamerrorreporter", "steamerrorreporter64", "steamservice",
            "QtWebEngineProcess", "CefSharp.BrowserSubprocess", "crashpad_handler", "CrashReportClient",
            "UnityCrashHandler32", "UnityCrashHandler64",
        };

        private readonly Game _game;
        private readonly string? _dir;
        /// <summary>The exact programs a title added by hand runs as (see <see cref="LaunchIdentity.Programs"/>).</summary>
        private readonly IReadOnlyList<string> _programs;
        /// <summary>
        /// For a title added by hand: its processes and everything they started. What the player added is often not the
        /// game itself but something that starts it (a launcher that hands over and exits, a batch file, a shortcut).
        /// </summary>
        private readonly ProcessFamily _family = new();
        /// <summary>Follow what the title's processes start. Store games are known by their folder, which is enough.</summary>
        private readonly bool _followChildren;
        /// <summary>
        /// Follow what the launch's own program goes on to start, for any title whose launch started a process: the
        /// program can hand over to something installed outside the game's folder (The Witcher 3's and Cyberpunk 2077's
        /// REDprelauncher hands over to REDlauncher, under %LOCALAPPDATA%), and that is still the title until the
        /// game's own process shows up. Unlike a title added by hand, what it starts is not taken for the game itself.
        /// </summary>
        private readonly bool _trackFamily;
        /// <summary>
        /// Nothing says where the title runs from (a link a store client opens, such as a Steam shortcut to a non-Steam
        /// game): whatever a launcher starts during this launch is taken for it.
        /// </summary>
        private readonly bool _followLaunchers;
        private readonly DateTime _launchedAt;
        /// <summary>Program path of each process seen in the last snapshot.</summary>
        private Dictionary<uint, string?> _paths = new();
        private uint _gameWindowPid;
        private readonly HashSet<uint> _baseline = new();   // launcher processes already running before the launch
        private readonly DateTime _started = DateTime.UtcNow;
        private DateTime? _windowSeenAt;
        private IntPtr _startingWindow;
        private readonly Dictionary<IntPtr, DateTime> _seenWindows = new();
        private string _lastLauncher = "";
        private readonly HashSet<IntPtr> _loggedWindows = new();
        private bool _gameSeen;
        private Windows.ApplicationModel.Store.Preview.InstallControl.AppInstallManager? _installs;
        /// <summary>A standard dialog with a progress bar (a launcher updating itself), seen in the last poll.</summary>
        private (string Owner, string Text, double? Fraction)? _progressDialog;
        /// <summary>Xbox's launch screen (Gaming Services) is up: it shows the game's splash and any update.</summary>
        private bool _xboxScreen;
        /// <summary>
        /// The Xbox app's main window, seen in the last poll while an Xbox game starts, minimised or not. Xbox sends a launch
        /// to the game's page in the Xbox app when it won't start the game directly (an update it wants first, a sign-in, the
        /// licence); the page opens behind the loading screen.
        /// </summary>
        private IntPtr _xboxApp;
        /// <summary>How long an Xbox game may show no sign of starting, with the Xbox app open, before its page's Play is pressed.</summary>
        private static readonly TimeSpan XboxAppAfter = TimeSpan.FromSeconds(4);
        /// <summary>Tries at pressing Play on the game's page (it may still be loading), a little apart.</summary>
        private const int XboxPlayTries = 4;
        private static readonly TimeSpan XboxPlayRetry = TimeSpan.FromSeconds(2);
        /// <summary>After Play was pressed: how long the game may take to show up before the player is pointed at the page.</summary>
        private static readonly TimeSpan XboxPlayGrace = TimeSpan.FromSeconds(15);
        private System.Threading.Tasks.Task<(XboxAppPlay.Result Result, string Detail)>? _xboxPlay;
        private int _xboxPlayTries;
        private DateTime _xboxPlayTriedAt;
        private DateTime? _xboxPlayPressedAt;
        private DateTime? _gameGoneAt;
        /// <summary>How many <see cref="GameRunning"/> asks in a row found the game gone.</summary>
        private int _goneAsks;
        /// <summary>How long the game may be gone (with nothing else starting it) before the launch counts as failed.</summary>
        private static readonly TimeSpan GoneFor = TimeSpan.FromSeconds(12);

        /// <param name="rootProcess">The process Windows started for the launch, when there was one.</param>
        /// <param name="launchedAt">When the launch began (UTC); only processes started since can be its children.</param>
        public LaunchMonitor(Game game, int? rootProcess = null, DateTime? launchedAt = null)
        {
            _game = game;
            _dir = GameIdentity.Folder(game);
            _programs = GameIdentity.Programs(game);
            var package = LaunchIdentity.PackageFamily(game);
            _launchedAt = (launchedAt ?? _started) - TimeSpan.FromSeconds(1);
            _followChildren = game.Source == GameSource.Manual;
            _trackFamily = _followChildren || rootProcess is int seeded && seeded > 4;
            _followLaunchers = _followChildren && _dir == null && package == null && _programs.Count == 0;
            // The started process may already have handed over and exited; it started when the launch did. Either way its
            // start time is kept, so its id isn't mistaken for it if Windows reuses the id later.
            if (_trackFamily && rootProcess is int root && root > 4)
                _family.Add((uint)root, Describe((uint)root).Started ?? _launchedAt);
            if (game.Source == GameSource.Manual)
                DebugLogger.Log($"[Launch] {game.Name} was added by hand: folder {_dir ?? "unknown"}, package {package ?? "none"}, "
                    + $"programs {(_programs.Count > 0 ? string.Join(", ", _programs) : "unknown")}, started process {rootProcess?.ToString() ?? "none"}");
            foreach (var p in Snapshot()) if (p.Launcher != null) _baseline.Add(p.Pid);
        }

        public TimeSpan Elapsed => DateTime.UtcNow - _started;

        /// <summary>
        /// The program whose window was handed over as the game: for a title added by hand, what it really runs as. Null
        /// until the game's window is ready, or when Windows wouldn't say.
        /// </summary>
        public string? GameProgram { get; private set; }

        public LaunchStage Poll()
        {
            var all = Snapshot();
            // An app is whatever it runs; the not-the-game list is for helpers in a game's folder.
            var gamePids = _gamePids;
            var launcherPids = all.Where(p => p.Launcher != null).ToDictionary(p => p.Pid, p => p.Launcher!);
            // Launchers started by this launch (not ones that were already running), minus background helpers.
            var running = all.Where(p => p.Launcher != null && !_baseline.Contains(p.Pid) && !BackgroundHelpers.Contains(p.Name))
                             .Select(p => p.Launcher!).Distinct().ToList();

            var (gameWindow, prompt) = ScanWindows(gamePids, launcherPids);
            if (gameWindow != IntPtr.Zero)
            {
                // Wait a beat once the window shows so we don't reveal a half-drawn splash.
                if (_startingWindow != gameWindow)
                {
                    _startingWindow = gameWindow;
                    _windowSeenAt = null;
                }
                _windowSeenAt ??= DateTime.UtcNow;
                if (DateTime.UtcNow - _windowSeenAt > TimeSpan.FromMilliseconds(700))
                {
                    GameProgram = _paths.GetValueOrDefault(_gameWindowPid);
                    HostApi.HostEvents.GameStarted(_game);
                    return new LaunchStage(L10n.Get("Ready"), 1, gameWindow, null);
                }
                OtherWindows = OtherWindows.Append(gameWindow).ToArray();
                return new LaunchStage(L10n.Format("Starting0", _game.Name), 0.94, IntPtr.Zero, prompt);
            }
            _windowSeenAt = null;

            // An Xbox game being updated before it starts: progress from Windows' install queue, and its errors.
            var update = XboxUpdate();
            if (update is { Error: int error })
                return new LaunchStage(L10n.Get("UpdateFailed"), 0, IntPtr.Zero, null,
                    Failure: L10n.Format("0CouldnTUpdate1", _game.Name, Scarlett.Services.Downloads.XboxInstaller.StoreError(error)));
            bool updating = update != null;

            // Nothing of the game after a while, but the Xbox app is there: Xbox sent the launch to the game's page in the
            // app instead of starting it (seen for every Xbox game on one Xbox Ally X with the new Xbox app), and the page
            // waits there. Its Play button does start the game: press it, and point the player at the page only if that fails.
            if (_xboxApp != IntPtr.Zero && gamePids.Count == 0 && !_xboxScreen && !updating && _progressDialog == null
                && Elapsed > XboxAppAfter && prompt is not { Native: true } && prompt is not { Alert: true })
            {
                if (XboxPlayPending())
                    return new LaunchStage(L10n.Format("XboxIsGetting0Ready", _game.Name), 0.4, IntPtr.Zero, null);
                prompt = new LaunchPrompt(_xboxApp, "Xbox app", WindowText(_xboxApp), L10n.Get("XboxAppInsteadOfGame"), new List<PromptButton>(),
                    Alert: true, Heading: L10n.Format("XboxAppOpened0Page", _game.Name));
                if (_xboxAppNoted.Add(_xboxApp)) DebugLogger.Log($"[Launch] {_game.Name}: still no sign of the game, the Xbox app is open; pointing the player at it");
                return new LaunchStage(L10n.Format("WaitingFor0", "Xbox app"), 0.35, IntPtr.Zero, prompt);
            }

            // The game (or Xbox's launch screen) ran and closed without the game's window appearing: it crashed,
            // or showed an error and quit.
            // The game's own launcher counts too: closed without Play, the launch is over.
            if (gamePids.Count > 0 || _folderLaunchers.Count > 0 || _xboxScreen || updating || _progressDialog != null) { _gameSeen = true; _gameGoneAt = null; }
            else if (_gameSeen && prompt == null && running.Count == 0)
            {
                _gameGoneAt ??= DateTime.UtcNow;
                if (DateTime.UtcNow - _gameGoneAt > GoneFor)
                    return new LaunchStage(L10n.Format("0Closed", _game.Name), 0, IntPtr.Zero, null,
                        Failure: L10n.Format("0ClosedBeforeItFinishedStarting", _game.Name));
            }
            else _gameGoneAt = null;

            if (_progressDialog is { } pd)
                return new LaunchStage($"{pd.Owner}: {pd.Text}" + (pd.Fraction is double f ? $" · {f:P0}" : ""),
                    0.2 + 0.5 * (pd.Fraction ?? 0), IntPtr.Zero, prompt);
            if (update is { } u)
                return new LaunchStage(L10n.Format("Updating0", _game.Name) + (u.Percent > 0 ? $" {u.Percent / 100:P0}" : ""),
                    0.15 + 0.6 * u.Percent / 100, IntPtr.Zero, prompt);

            var ac = AntiCheats.FirstOrDefault(a => Process.GetProcessesByName(a.Process).Length > 0);
            if (gamePids.Count > 0 && ac.Name != null) return new LaunchStage(L10n.Format("Starting0", ac.Name), 0.65, IntPtr.Zero, prompt);
            if (gamePids.Count > 0) return new LaunchStage(L10n.Format("Loading0", _game.Name), 0.8, IntPtr.Zero, prompt);

            // An intermediate launcher (not the store client we started from) means we're one hop further.
            var storeClient = _game.Source switch { GameSource.Steam => "Steam", GameSource.Epic => "Epic Games", GameSource.Gog => "GOG Galaxy", GameSource.Xbox => "Xbox", _ => "" };
            var hop = running.FirstOrDefault(n => n != storeClient && n != "Steam" && n != "Epic Games" && n != "Xbox");
            if (hop != null)
            {
                _lastLauncher = hop;
                return new LaunchStage(L10n.Format("WaitingFor0", hop), 0.5, IntPtr.Zero, prompt);
            }

            // The title's launcher is up, waiting for the player's Play (The Witcher 3's and Cyberpunk 2077's
            // REDlauncher): say who, instead of a "Starting" that never moves on its own. The loading screen offers
            // its window — and shows it — for the player.
            if (_folderLauncherName != null)
                return new LaunchStage(L10n.Format("WaitingFor0", _folderLauncherName), 0.5, IntPtr.Zero, prompt);

            switch (_game.Source)
            {
                case GameSource.Steam:
                    if (Process.GetProcessesByName("steam").Length == 0) return new LaunchStage(L10n.Get("StartingSteam"), 0.12, IntPtr.Zero, prompt);
                    if (SteamRunningAppId() != _game.SourceId) return new LaunchStage(L10n.Get("SteamIsGettingTheGameReady"), 0.3, IntPtr.Zero, prompt);
                    if (ac.Name != null) return new LaunchStage(L10n.Format("Starting0", ac.Name), 0.5, IntPtr.Zero, prompt);
                    return new LaunchStage(L10n.Get("StartingTheGame"), 0.45, IntPtr.Zero, prompt);
                case GameSource.Epic:
                    if (Process.GetProcessesByName("legendary").Length > 0) return new LaunchStage(L10n.Get("SigningInToEpicGames"), 0.3, IntPtr.Zero, prompt);
                    if (Process.GetProcessesByName("EpicGamesLauncher").Length > 0) return new LaunchStage(L10n.Get("EpicGamesIsGettingTheGameReady"), 0.35, IntPtr.Zero, prompt);
                    return new LaunchStage(L10n.Get("StartingTheGame"), 0.4, IntPtr.Zero, prompt);
                case GameSource.Xbox:
                    return new LaunchStage(_xboxScreen ? L10n.Format("XboxIsGetting0Ready", _game.Name) : L10n.Get("StartingTheGame"), 0.35, IntPtr.Zero, prompt);
                default:
                    return new LaunchStage(_lastLauncher.Length > 0 ? L10n.Format("WaitingFor0", _lastLauncher) : L10n.Get("Starting"), 0.3, IntPtr.Zero, prompt);
            }
        }

        /// <summary>
        /// Press Play on the game's page in the Xbox app, off the poll (reading the page is a trip to another program), a few
        /// times while the page may still be loading, and never again once pressed. True while that is still going: a try
        /// running or due, or a press the game hasn't answered yet.
        /// </summary>
        private bool XboxPlayPending()
        {
            var now = DateTime.UtcNow;
            if (_xboxPlayPressedAt is DateTime pressed) return now - pressed < XboxPlayGrace;
            if (_xboxPlay is { } running)
            {
                if (!running.IsCompleted) return true;
                var (result, detail) = running.Result;
                _xboxPlay = null;
                DebugLogger.Log($"[Launch] {_game.Name}: Xbox app page, try {_xboxPlayTries}: {result} {detail}");
                if (result == XboxAppPlay.Result.Pressed) { _xboxPlayPressedAt = now; return true; }
            }
            if (_xboxPlayTries >= XboxPlayTries) return false;
            if (_xboxPlayTries > 0 && now - _xboxPlayTriedAt < XboxPlayRetry) return true;
            _xboxPlayTries++;
            _xboxPlayTriedAt = now;
            IntPtr window = _xboxApp;
            var names = new List<string> { _game.Name };
            if (!string.IsNullOrWhiteSpace(_game.StoreName)) names.Add(_game.StoreName);
            _xboxPlay = System.Threading.Tasks.Task.Run(() =>
            {
                var result = XboxAppPlay.TryPress(window, names, out var detail);
                return (result, detail);
            });
            return true;
        }

        /// <summary>
        /// True while any of the game's own processes is running. Asked every couple of seconds once the game is handed
        /// over; gone at two asks in a row is the game ending (the shell returns to Home on the same rule): game.exited.
        /// </summary>
        public bool GameRunning()
        {
            bool running = Snapshot().Any(p => p.IsGame && p.Launcher == null);
            _goneAsks = running ? 0 : _goneAsks + 1;
            if (_goneAsks == 1) DebugLogger.Log($"[Launch] {_game.Name}: no game process seen");
            if (_goneAsks == 2) HostApi.HostEvents.GameExited(_game);
            return running;
        }

        /// <summary>
        /// The program of the title's process that owns the window in front (as of the last <see cref="GameRunning"/> or
        /// <see cref="Poll"/>), or null when something else is in front. For a title added by hand this is how the game
        /// behind a launcher is found: the launcher's window was handed over, and the game it starts comes later.
        /// </summary>
        public string? ForegroundProgram()
        {
            var front = GetForegroundWindow();
            if (front == IntPtr.Zero || !GetWindowRect(front, out var r) || r.Right - r.Left < 640 || r.Bottom - r.Top < 360) return null;
            GetWindowThreadProcessId(front, out uint pid);
            if (!_gamePids.Contains(pid) && HostedAppProcess(front) is uint hosted) pid = hosted;
            return _gamePids.Contains(pid) ? _paths.GetValueOrDefault(pid) : null;
        }

        private static string? SteamRunningAppId() =>
            Registry.CurrentUser.OpenSubKey(@"Software\Valve\Steam")?.GetValue("RunningAppID") is int id && id != 0 ? id.ToString() : null;

        // ── Processes ───────────────────────────────────────────────────

        private sealed record Proc(uint Pid, string Name, string? Path, bool IsGame, string? Launcher, DateTime? Started);

        private List<Proc> Snapshot()
        {
            var all = new List<Proc>();
            var running = new List<ProcessEntry>();
            var paths = new Dictionary<uint, string?>();
            Dictionary<uint, DateTime?>? launchers = _followLaunchers ? new() : null;
            foreach (var (pid, parent, name) in RunningProcesses())
            {
                if (pid <= 4 || pid == Environment.ProcessId) continue;
                var (path, family, started) = Describe(pid);
                bool isGame = LaunchIdentity.Matches(_game, _dir, _programs, path, family);
                string? launcher = null;
                // An app that is itself a launcher (the Xbox app, Steam, the EA app...) is what was asked for, not a hop on the way.
                if (!(isGame && _game.IsApp))
                    foreach (var l in Launchers)
                        if (name.Equals(l.Process, StringComparison.OrdinalIgnoreCase)
                            && (l.PathHint == null || (path?.Contains(l.PathHint, StringComparison.OrdinalIgnoreCase) ?? false)))
                        { launcher = l.Name; break; }
                paths[pid] = path;
                if (_trackFamily)
                {
                    running.Add(new ProcessEntry(pid, parent, name, started));
                    if (isGame) _family.Add(pid, started);
                    if (launcher != null) launchers?.TryAdd(pid, started);
                }
                all.Add(new Proc(pid, name, path, isGame, launcher, started));
            }
            if (_trackFamily && (_family.Count > 0 || launchers is { Count: > 0 }))
                _family.Grow(running, _launchedAt, process => !NeverTheGame.Contains(process.Name) && !BackgroundHelpers.Contains(process.Name), launchers);

            var result = new List<Proc>();
            var gamePids = new HashSet<uint>();
            var folderLaunchers = new HashSet<uint>();
            string? launcherName = null;
            foreach (var p in all)
            {
                bool isGame = p.IsGame || _family.Contains(p.Pid);
                if (isGame && !p.IsGame && _loggedProcesses.Add(p.Pid))
                    DebugLogger.Log($"[Launch] {_game.Name}: following {p.Name} ({p.Path ?? "path unknown"}), started by the launch");
                // What the launch's program went on to start, where the folder match doesn't know it: an external
                // launcher (REDlauncher) or an installer. The title's sidekick — kept like a folder launcher (its
                // window may be shown, the launch is still going), but never taken for the game itself.
                bool sidekick = LaunchIdentity.IsSidekick(_followChildren, isGame, p.IsGame);
                if (isGame && p.Launcher == null && !sidekick && (_game.IsApp || !IsHelper(p.Name))) gamePids.Add(p.Pid);
                else if (isGame && p.Launcher == null && (IsFolderLauncher(p.Name) || sidekick))
                {
                    folderLaunchers.Add(p.Pid);
                    if (p.Name.Contains("Launcher", StringComparison.OrdinalIgnoreCase))
                    {
                        if (sidekick) launcherName = p.Name;  // the external launcher is the one with the window
                        else launcherName ??= p.Name;
                    }
                }
                // A GOG game started through GOG Galaxy (Settings → Library → GOG): the client hands the launch to
                // an external launcher (REDlauncher, under %LOCALAPPDATA%) through a helper that's already gone, so
                // there's no family link and the folder doesn't know it. A launcher-shaped process that started for
                // this launch is that launcher: kept like the title's own (its window may be shown, the launch is
                // still going), never taken for the game itself.
                else if (_game.Source == GameSource.Gog && !isGame && p.Launcher == null
                    && p.Started is DateTime startedAt && startedAt >= _launchedAt && IsFolderLauncher(p.Name))
                {
                    folderLaunchers.Add(p.Pid);
                    launcherName ??= p.Name;
                    if (_loggedProcesses.Add(p.Pid))
                        DebugLogger.Log($"[Launch] {_game.Name}: {p.Name} ({p.Path ?? "path unknown"}) started for this launch, taken for its launcher");
                }
                if ((isGame && !sidekick) || p.Launcher != null) result.Add(p with { IsGame = isGame });
            }
            _paths = paths;
            _gamePids = gamePids;
            _folderLaunchers = folderLaunchers;
            _folderLauncherName = launcherName;
            return result;
        }

        private readonly HashSet<uint> _loggedProcesses = new();
        private readonly HashSet<IntPtr> _xboxAppNoted = new();
        /// <summary>The title's own processes in the last snapshot: not launchers, and not helpers in its folder.</summary>
        private HashSet<uint> _gamePids = new();
        /// <summary>
        /// The game's own launcher in its folder (The Witcher 3's REDprelauncher): not the game, and waiting for the
        /// player to press Play before the game starts.
        /// </summary>
        private HashSet<uint> _folderLaunchers = new();
        /// <summary>
        /// What to call the title's launcher on the loading screen, while one is up: the external launcher's process
        /// name (REDlauncher), else the folder launcher's (REDprelauncher). Null when nothing launcher-shaped is up.
        /// </summary>
        private string? _folderLauncherName;

        private static bool IsHelper(string name) => NotTheGame.Any(n => name.Contains(n, StringComparison.OrdinalIgnoreCase));

        private static bool IsFolderLauncher(string name) =>
            name.Contains("Launcher", StringComparison.OrdinalIgnoreCase)
            && !AntiCheats.Any(a => a.Process.Equals(name, StringComparison.OrdinalIgnoreCase));

        /// <summary>Every running process with its parent's id and its name (without ".exe").</summary>
        internal static List<(uint Pid, uint Parent, string Name)> RunningProcesses()
        {
            var list = new List<(uint, uint, string)>();
            var snapshot = CreateToolhelp32Snapshot(0x2 /* TH32CS_SNAPPROCESS */, 0);
            if (snapshot != IntPtr.Zero && snapshot != new IntPtr(-1))
            {
                try
                {
                    var entry = new PROCESSENTRY32W { dwSize = (uint)Marshal.SizeOf<PROCESSENTRY32W>() };
                    for (bool more = Process32FirstW(snapshot, ref entry); more; more = Process32NextW(snapshot, ref entry))
                    {
                        var name = entry.szExeFile ?? "";
                        if (name.EndsWith(".exe", StringComparison.OrdinalIgnoreCase)) name = name[..^4];
                        list.Add((entry.th32ProcessID, entry.th32ParentProcessID, name));
                    }
                }
                finally { CloseHandle(snapshot); }
                if (list.Count > 0) return list;
            }
            // No snapshot: still list the processes, without who started them.
            foreach (var p in Process.GetProcesses())
            {
                list.Add(((uint)p.Id, 0, p.ProcessName));
                p.Dispose();
            }
            return list;
        }

        // ── Windows: the game's window, and prompts that need the player ─

        private (IntPtr Game, LaunchPrompt? Prompt) ScanWindows(HashSet<uint> gamePids, Dictionary<uint, string> launcherPids)
        {
            int screenW = GetSystemMetrics(0), screenH = GetSystemMetrics(1);
            IntPtr game = IntPtr.Zero;
            LaunchPrompt? prompt = null;   // needs the player
            LaunchPrompt? offer = null;    // can be shown (Y), but is just progress or the launcher's normal UI
            LaunchPrompt? launcherWindow = null; // a launcher's own window that has been up a while (the newest)
            DateTime launcherWindowSeen = default;
            _progressDialog = null;
            _xboxScreen = false;
            _xboxApp = IntPtr.Zero;
            bool watchXboxApp = _game.Source == GameSource.Xbox && !_game.IsApp;
            _minimizedGameWindow = IntPtr.Zero;
            var now = DateTime.UtcNow;
            var visible = new HashSet<IntPtr>();
            var others = new List<IntPtr>();

            EnumWindows((hwnd, _) =>
            {
                if (!IsWindowVisible(hwnd)) return true;
                GetWindowThreadProcessId(hwnd, out uint pid);
                if (!gamePids.Contains(pid) && HostedAppProcess(hwnd) is uint hosted) pid = hosted;
                bool fromGame = gamePids.Contains(pid);
                bool fromLauncher = launcherPids.TryGetValue(pid, out var launcherName);
                // The Xbox app's main window counts minimised too: the game's page may have opened in it without restoring it.
                if (watchXboxApp && _xboxApp == IntPtr.Zero && fromLauncher && launcherName == "Xbox app"
                    && GetWindow(hwnd, 4 /* GW_OWNER */) == IntPtr.Zero && (GetWindowLong(hwnd, -20 /* GWL_EXSTYLE */) & 0x80 /* WS_EX_TOOLWINDOW */) == 0
                    && GetWindowTextLength(hwnd) > 0 && !IsHidden(hwnd))
                    _xboxApp = hwnd;
                if (IsIconic(hwnd))
                {
                    // The game's own window minimized while the launch was still going (a game can minimize itself
                    // switching to full screen; Cyberpunk 2077 does): an iconic window is invisible to everything
                    // below, so it is noted here and the loading screen brings it back — waiting for a hand-over to
                    // a window nobody can see would never end.
                    if (fromGame) _minimizedGameWindow = hwnd;
                    return true;
                }
                bool fromFolderLauncher = !fromGame && !fromLauncher && _folderLaunchers.Contains(pid);
                if (fromFolderLauncher) { fromLauncher = true; launcherName = _game.Name; }
                if (!fromGame && !fromLauncher && _game.Source != GameSource.Xbox) return true;
                if (!GetWindowRect(hwnd, out var r)) return true;
                int w = r.Right - r.Left, h = r.Bottom - r.Top;
                if (w < 120 || h < 60) return true; // tray helpers, tooltips
                var className = ClassName(hwnd);
                if (className.Equals("GAMINGSERVICESUI_HOSTING_WINDOW_CLASS", StringComparison.OrdinalIgnoreCase))
                {
                    // Xbox's launch screen: the game's splash, and progress while it updates (or an error it can't
                    // tell us about). It's a loading step; the player can still look at it (Y).
                    Track(hwnd, "Xbox", className, w, h);
                    visible.Add(hwnd);
                    others.Add(hwnd);
                    if (!IsHidden(hwnd))
                    {
                        _xboxScreen = true;
                        offer ??= new LaunchPrompt(hwnd, "Xbox", WindowText(hwnd), "", new List<PromptButton>(), Hint: L10n.Get("XboxIsGettingTheGameReadyPressYToSeeItsScreen"));
                    }
                    return true;
                }
                if (!fromGame && !fromLauncher) return true;
                Track(hwnd, fromLauncher ? launcherName! : "game", className, w, h);
                visible.Add(hwnd);

                // A standard Windows dialog (message box) from the game or a launcher: relay it.
                if (className == "#32770")
                {
                    var (text, buttons, hasProgress, fraction) = ReadDialog(hwnd);
                    var owner = fromLauncher ? launcherName! : _gameName();
                    if (hasProgress)
                    {
                        // A dialog with a progress bar (e.g. "Minecraft Updater"): a loading step, not a question.
                        _progressDialog ??= (owner, FirstLine(text) is { Length: > 0 } line ? line : WindowText(hwnd), fraction);
                        offer ??= new LaunchPrompt(hwnd, owner, WindowText(hwnd), "", new List<PromptButton>(), Hint: L10n.Format("0IsWorkingPressYToSeeIt", owner));
                        others.Add(hwnd);
                        return true;
                    }
                    if (buttons.Count > 0)
                    {
                        prompt ??= new LaunchPrompt(hwnd, owner, WindowText(hwnd), text, buttons);
                        others.Add(hwnd);
                        return true;
                    }
                }

                bool owned = GetWindow(hwnd, 4 /* GW_OWNER */) != IntPtr.Zero;
                bool large = w >= screenW * 0.7 && h >= screenH * 0.7;
                // A console (a batch file starting the game, or the game's own log window) is never the game's window.
                if (!_game.IsApp && className is "ConsoleWindowClass" or "CASCADIA_HOSTING_WINDOW_CLASS") { others.Add(hwnd); return true; }
                // An app's main window is the app (no splash screens or launchers to wait out), at any reasonable size.
                bool settledWindowed = _game.IsApp ? w >= 480 && h >= 300
                    : w >= 960 && h >= 540 && now - _seenWindows[hwnd] > TimeSpan.FromSeconds(8);
                if (fromGame && !owned && (large || settledWindowed))
                {
                    if (game == IntPtr.Zero || large) { game = hwnd; _gameWindowPid = pid; }
                    return true;
                }

                others.Add(hwnd); // kept behind the loading screen

                // A window from the game that isn't the game: a titled window that stays up is usually an error or a
                // question (e.g. the Minecraft Launcher's error window). Splash screens have no title bar, so untitled windows
                // get longer (a splash can sit there a while), but a stub like Minecraft: Java Edition's
                // "click here to use the launcher to play" must not leave the loading screen up forever.
                if (fromGame && prompt == null && now - _seenWindows[hwnd] > TimeSpan.FromSeconds(HasTitleBar(hwnd) ? 3 : 20) && !IsHidden(hwnd))
                    prompt = new LaunchPrompt(hwnd, _game.Name, WindowText(hwnd), "", new List<PromptButton>(), Alert: true);

                // A custom launcher window that has stayed up a while may want the player (sign-in,
                // "play offline?", a cloud save conflict, updates). It can't be read; the loading screen offers to show
                // it (Y). The newest one is offered: a question a client opens during the launch, not the client's own
                // window that was already up behind it. The game's own launcher waits for Play, so it is offered sooner.
                if (fromLauncher && now - _seenWindows[hwnd] > TimeSpan.FromSeconds(fromFolderLauncher ? 3 : 15) && !IsHidden(hwnd)
                    && (launcherWindow == null || _seenWindows[hwnd] > launcherWindowSeen))
                {
                    launcherWindow = new LaunchPrompt(hwnd, launcherName!, WindowText(hwnd), "", new List<PromptButton>(), FolderLauncher: fromFolderLauncher);
                    launcherWindowSeen = _seenWindows[hwnd];
                }
                return true;
            }, IntPtr.Zero);
            offer ??= launcherWindow;
            prompt ??= offer;
            OtherWindows = others;

            foreach (var gone in _seenWindows.Keys.Where(k => !visible.Contains(k)).ToList()) _seenWindows.Remove(gone);
            return (game, prompt);
        }

        private string _gameName() => _game.Name;

        /// <summary>
        /// Store (UWP) apps draw inside a frame owned by ApplicationFrameHost; the app's own process owns the CoreWindow in it.
        /// Returns that process, or null for any other window.
        /// </summary>
        private static uint? HostedAppProcess(IntPtr hwnd)
        {
            if (!ClassName(hwnd).Equals("ApplicationFrameWindow", StringComparison.Ordinal)) return null;
            var core = FindWindowEx(hwnd, IntPtr.Zero, "Windows.UI.Core.CoreWindow", null);
            if (core == IntPtr.Zero) return null;
            GetWindowThreadProcessId(core, out uint pid);
            return pid == 0 ? null : pid;
        }

        /// <summary>
        /// A window the player could be using instead of Scarlett: visible, not ours, and not part of the Windows shell.
        /// Used to let an app's loading screen go when the app comes to the front in a way it can't recognise.
        /// </summary>
        public static bool IsOtherAppWindow(IntPtr hwnd)
        {
            if (hwnd == IntPtr.Zero || !IsWindowVisible(hwnd) || IsIconic(hwnd)) return false;
            GetWindowThreadProcessId(hwnd, out uint pid);
            if (pid == 0 || pid == Environment.ProcessId) return false;
            try
            {
                using var owner = Process.GetProcessById((int)pid);
                return !SystemSurfaces.Contains(owner.ProcessName);
            }
            catch (ArgumentException) { return false; } // already closed
        }

        /// <summary>Note a window seen during the launch (logged once, so a stuck launch can be understood from the log).</summary>
        private void Track(IntPtr hwnd, string owner, string className, int w, int h)
        {
            if (!_seenWindows.ContainsKey(hwnd)) _seenWindows[hwnd] = DateTime.UtcNow;
            if (_loggedWindows.Add(hwnd))
                DebugLogger.Log($"[Launch] window from {owner}: {className} {w}x{h} \"{WindowText(hwnd)}\"{(HasTitleBar(hwnd) ? " titled" : "")}{(GetWindow(hwnd, 4) != IntPtr.Zero ? " owned" : "")}");
        }

        private static bool HasTitleBar(IntPtr hwnd) => (GetWindowLong(hwnd, -16 /* GWL_STYLE */) & 0x00C00000 /* WS_CAPTION */) == 0x00C00000;

        /// <summary>
        /// Not meant to be seen: hidden by its own app, click-through or never activated. Xbox mode cloaks every app that
        /// isn't in front (DWM_CLOAKED_SHELL), which doesn't count: those windows are real and waiting.
        /// </summary>
        private static bool IsHidden(IntPtr hwnd)
        {
            if (DwmGetWindowAttribute(hwnd, 14 /* DWMWA_CLOAKED */, out int cloaked, sizeof(int)) == 0 && (cloaked & 1 /* DWM_CLOAKED_APP */) != 0) return true;
            int ex = GetWindowLong(hwnd, -20 /* GWL_EXSTYLE */);
            return (ex & 0x00000020 /* WS_EX_TRANSPARENT */) != 0 || (ex & 0x08000000 /* WS_EX_NOACTIVATE */) != 0;
        }

        /// <summary>Launcher / splash windows seen in the last poll (everything that isn't the game's own window).</summary>
        public IReadOnlyList<IntPtr> OtherWindows { get; private set; } = Array.Empty<IntPtr>();

        private IntPtr _minimizedGameWindow;

        /// <summary>The game's own window, minimized while the launch was going (seen in the last poll), if any.</summary>
        public IntPtr MinimizedGameWindow => _minimizedGameWindow;

        /// <summary>Keep detected launchers below the loading surface without changing focus.</summary>
        public static void PushBehind(IEnumerable<IntPtr> windows)
        {
            foreach (var window in windows)
                if (IsWindow(window) && (GetWindowLong(window, -20 /* GWL_EXSTYLE */) & 0x8 /* WS_EX_TOPMOST */) != 0)
                    SetWindowPos(window, HWND_NOTOPMOST, 0, 0, 0, 0, NoSizeMoveActivate);
        }

        private static readonly HashSet<string> SystemSurfaces = new(StringComparer.OrdinalIgnoreCase)
        {
            "explorer", "GameBar", "GameBarFTServer", "TextInputHost", "ShellExperienceHost",
            "StartMenuExperienceHost", "SearchHost", "dwm", "ShellHost", "XboxGameBarWidgets", "LockApp",
        };

        /// <summary>Raise the loading surface only if another app covers its centre. Never activate it.</summary>
        public static void KeepLoadingAboveCover(IntPtr loadingWindow)
        {
            if (!GetWindowRect(loadingWindow, out var bounds)) return;
            var hit = WindowFromPoint(new POINT { X = (bounds.Left + bounds.Right) / 2, Y = (bounds.Top + bounds.Bottom) / 2 });
            var covering = GetAncestor(hit, 2 /* GA_ROOT */);
            if (covering == IntPtr.Zero || covering == loadingWindow) return;
            GetWindowThreadProcessId(covering, out uint pid);
            if (pid == 0 || pid == Environment.ProcessId) return;
            try
            {
                using var owner = Process.GetProcessById((int)pid);
                if (!SystemSurfaces.Contains(owner.ProcessName)) SetTopmost(loadingWindow, true);
            }
            catch (ArgumentException) { } // the splash window already closed
        }

        /// <summary>Text (static labels) and push buttons of a classic dialog.</summary>
        private static (string Text, List<PromptButton> Buttons, bool HasProgress, double? Fraction) ReadDialog(IntPtr dialog)
        {
            var text = new StringBuilder();
            var buttons = new List<PromptButton>();
            bool hasProgress = false;
            double? fraction = null;
            EnumChildWindows(dialog, (child, _) =>
            {
                if (!IsWindowVisible(child)) return true;
                var cls = ClassName(child);
                if (cls.Equals("msctls_progress32", StringComparison.OrdinalIgnoreCase))
                {
                    hasProgress = true;
                    if ((GetWindowLong(child, -16 /* GWL_STYLE */) & 0x08 /* PBS_MARQUEE */) == 0)
                    {
                        long low = (long)SendMessage(child, 0x0407 /* PBM_GETRANGE */, (IntPtr)1, IntPtr.Zero);
                        long high = (long)SendMessage(child, 0x0407 /* PBM_GETRANGE */, IntPtr.Zero, IntPtr.Zero);
                        long pos = (long)SendMessage(child, 0x0408 /* PBM_GETPOS */, IntPtr.Zero, IntPtr.Zero);
                        if (high > low) fraction = Math.Clamp((double)(pos - low) / (high - low), 0, 1);
                    }
                    return true;
                }
                var label = WindowText(child).Replace("&", "").Trim();
                if (label.Length == 0) return true;
                if (cls == "Button")
                {
                    int style = GetWindowLong(child, -16 /* GWL_STYLE */) & 0x0F;
                    // BS_PUSHBUTTON (0) / BS_DEFPUSHBUTTON (1) only: skip check boxes, radio buttons, group boxes.
                    if ((style == 0 || style == 1) && IsWindowEnabled(child)) buttons.Add(new PromptButton(label, child));
                }
                else if (cls == "Static" || cls == "RichEdit20W" || cls == "Edit")
                {
                    if (text.Length > 0) text.Append('\n');
                    text.Append(label);
                }
                return true;
            }, IntPtr.Zero);
            return (text.ToString(), buttons, hasProgress, fraction);
        }

        private static string FirstLine(string text) => text.Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries).FirstOrDefault() ?? "";

        /// <summary>This Xbox game's update in Windows' install queue: progress, or the error it stopped with. Null when none.</summary>
        private (double Percent, int? Error)? XboxUpdate()
        {
            if (_game.Source != GameSource.Xbox) return null;
            try
            {
                _installs ??= new Windows.ApplicationModel.Store.Preview.InstallControl.AppInstallManager();
                foreach (var item in _installs.AppInstallItems)
                {
                    if (!item.PackageFamilyName.Equals(_game.SourceId, StringComparison.OrdinalIgnoreCase)) continue;
                    var st = item.GetCurrentStatus();
                    switch (st.InstallState)
                    {
                        case Windows.ApplicationModel.Store.Preview.InstallControl.AppInstallState.Completed:
                        case Windows.ApplicationModel.Store.Preview.InstallControl.AppInstallState.Canceled:
                            continue;
                        case Windows.ApplicationModel.Store.Preview.InstallControl.AppInstallState.Error:
                            DebugLogger.Log($"[Launch] {_game.Name} update failed: 0x{st.ErrorCode?.HResult:X8}");
                            return (st.PercentComplete, st.ErrorCode?.HResult ?? unchecked((int)0x80004005));
                        default:
                            return (st.PercentComplete, null);
                    }
                }
            }
            catch (Exception ex) { DebugLogger.Log($"[Launch] install queue check failed: {ex.Message}"); }
            return null;
        }

        /// <summary>Press a relayed dialog button for the player.</summary>
        public static void Click(PromptButton button) => PostMessage(button.Hwnd, 0x00F5 /* BM_CLICK */, IntPtr.Zero, IntPtr.Zero);

        public static bool IsAlive(IntPtr hwnd) => IsWindow(hwnd) && IsWindowVisible(hwnd);

        public static bool IsCloaked(IntPtr hwnd) =>
            DwmGetWindowAttribute(hwnd, 14 /* DWMWA_CLOAKED */, out int cloaked, sizeof(int)) == 0 && cloaked != 0;

        private static string ClassName(IntPtr hwnd)
        {
            var sb = new StringBuilder(256);
            GetClassName(hwnd, sb, sb.Capacity);
            return sb.ToString();
        }

        private static string WindowText(IntPtr hwnd)
        {
            int len = GetWindowTextLength(hwnd);
            if (len <= 0) return "";
            var sb = new StringBuilder(len + 1);
            GetWindowText(hwnd, sb, sb.Capacity);
            return sb.ToString();
        }

        private static (string? Path, string? Family, DateTime? Started) Describe(uint pid)
        {
            var h = OpenProcess(0x1000, false, pid);
            if (h == IntPtr.Zero) return (null, null, null);
            try
            {
                string? path = null, family = null;
                var sb = new StringBuilder(1024);
                int len = sb.Capacity;
                if (QueryFullProcessImageName(h, 0, sb, ref len)) path = sb.ToString();
                uint flen = 256;
                var fsb = new StringBuilder((int)flen);
                if (GetPackageFamilyName(h, ref flen, fsb) == 0) family = fsb.ToString();
                DateTime? started = GetProcessTimes(h, out long created, out _, out _, out _) && created > 0 ? DateTime.FromFileTimeUtc(created) : null;
                return (path, family, started);
            }
            finally { CloseHandle(h); }
        }

        // ── Window ordering helpers for the launch screen ───────────────

        private static readonly IntPtr HWND_TOPMOST = new(-1), HWND_NOTOPMOST = new(-2);
        private const uint NoSizeMoveActivate = 0x0001 | 0x0002 | 0x0010;

        /// <summary>Keep Scarlett above everything (store clients, launchers) while the game loads.</summary>
        public static void SetTopmost(IntPtr hwnd, bool topmost) =>
            SetWindowPos(hwnd, topmost ? HWND_TOPMOST : HWND_NOTOPMOST, 0, 0, 0, 0, NoSizeMoveActivate);

        /// <summary>
        /// Put a launcher's window above the (topmost) loading screen so the player can answer it, and give it the
        /// foreground. Returns true once the window's program is in front.
        /// </summary>
        public static bool Surface(IntPtr hwnd)
        {
            SetWindowPos(hwnd, HWND_TOPMOST, 0, 0, 0, 0, 0x0001 | 0x0002);
            ShowWindow(hwnd, 9 /* SW_RESTORE */);
            GetWindowThreadProcessId(hwnd, out uint pid);
            if (pid != 0) AllowSetForegroundWindow(pid);
            if (SetForegroundWindow(hwnd) && SameProcess(GetForegroundWindow(), hwnd)) return true;
            // Y came from the controller, which Windows doesn't count as input when it decides who may take the
            // foreground. A harmless Alt tap does count (as in App.TakeForeground).
            keybd_event(0x12 /* VK_MENU */, 0, 0, UIntPtr.Zero);
            keybd_event(0x12 /* VK_MENU */, 0, 0x2 /* KEYEVENTF_KEYUP */, UIntPtr.Zero);
            SetForegroundWindow(hwnd);
            return SameProcess(GetForegroundWindow(), hwnd);
        }

        /// <summary>
        /// Both windows belong to the same program. A launcher often moves the foreground to another of its own windows
        /// (its modal dialog, say) when one of them is activated.
        /// </summary>
        public static bool SameProcess(IntPtr a, IntPtr b)
        {
            if (a == IntPtr.Zero || b == IntPtr.Zero) return false;
            if (a == b) return true;
            GetWindowThreadProcessId(a, out uint pa);
            GetWindowThreadProcessId(b, out uint pb);
            return pa != 0 && pa == pb;
        }

        /// <summary>Undo <see cref="Surface"/> (if the window is still around).</summary>
        public static void Unsurface(IntPtr hwnd)
        {
            if (IsWindow(hwnd)) SetWindowPos(hwnd, HWND_NOTOPMOST, 0, 0, 0, 0, NoSizeMoveActivate);
        }

        public static IntPtr Foreground => GetForegroundWindow();

        /// <summary>Keep ordinary startup windows from claiming focus while the loader is active.</summary>
        public static void LockForeground(bool locked) => LockSetForegroundWindow(locked ? 1u : 2u);

        /// <summary>
        /// Restore or show <paramref name="hwnd"/> if it needs it, then give it the foreground. Another program's window
        /// is restored or shown with ShowWindowAsync: ShowWindow waits for that window's thread to handle it, and a
        /// game just unfrozen (or hung) may not for seconds, which held Scarlett's UI thread with it. Scarlett's own
        /// windows keep the synchronous call, so they are shown before they take the foreground.
        /// </summary>
        public static void BringToFront(IntPtr hwnd)
        {
            if (GetForegroundWindow() == hwnd) return;
            int show = IsIconic(hwnd) ? 9 /* SW_RESTORE */ : !IsWindowVisible(hwnd) ? 4 /* SW_SHOWNOACTIVATE */ : 0;
            if (show != 0)
            {
                GetWindowThreadProcessId(hwnd, out uint pid);
                if (pid != 0 && pid != (uint)Environment.ProcessId) ShowWindowAsync(hwnd, show);
                else ShowWindow(hwnd, show);
            }
            SetForegroundWindow(hwnd);
        }

        private delegate bool EnumWindowsProc(IntPtr hwnd, IntPtr lParam);
        [StructLayout(LayoutKind.Sequential)] private struct POINT { public int X, Y; }
        [StructLayout(LayoutKind.Sequential)] private struct RECT { public int Left, Top, Right, Bottom; }
        [DllImport("user32.dll")] private static extern bool EnumWindows(EnumWindowsProc cb, IntPtr lParam);
        [DllImport("user32.dll")] private static extern bool EnumChildWindows(IntPtr parent, EnumWindowsProc cb, IntPtr lParam);
        [DllImport("user32.dll")] private static extern bool IsWindowVisible(IntPtr hwnd);
        [DllImport("user32.dll")] private static extern bool IsWindow(IntPtr hwnd);
        [DllImport("user32.dll")] private static extern bool IsIconic(IntPtr hwnd);
        [DllImport("user32.dll")] private static extern bool IsWindowEnabled(IntPtr hwnd);
        [DllImport("user32.dll")] private static extern IntPtr GetWindow(IntPtr hwnd, uint cmd);
        [DllImport("user32.dll")] private static extern bool GetWindowRect(IntPtr hwnd, out RECT r);
        [DllImport("user32.dll")] private static extern uint GetWindowThreadProcessId(IntPtr hwnd, out uint pid);
        [DllImport("user32.dll")] private static extern IntPtr WindowFromPoint(POINT point);
        [DllImport("user32.dll")] private static extern IntPtr GetAncestor(IntPtr hwnd, uint flags);
        [DllImport("user32.dll", CharSet = CharSet.Unicode)] private static extern IntPtr FindWindowEx(IntPtr parent, IntPtr after, string? className, string? title);
        [DllImport("user32.dll")] private static extern bool SetWindowPos(IntPtr hwnd, IntPtr after, int x, int y, int cx, int cy, uint flags);
        [DllImport("user32.dll")] private static extern bool SetForegroundWindow(IntPtr hwnd);
        [DllImport("user32.dll")] private static extern IntPtr GetForegroundWindow();
        [DllImport("user32.dll")] private static extern bool LockSetForegroundWindow(uint code);
        [DllImport("user32.dll")] private static extern bool AllowSetForegroundWindow(uint pid);
        [DllImport("user32.dll")] private static extern void keybd_event(byte vk, byte scan, uint flags, UIntPtr extra);
        [DllImport("user32.dll")] private static extern bool ShowWindow(IntPtr hwnd, int cmd);
        [DllImport("user32.dll")] private static extern bool ShowWindowAsync(IntPtr hwnd, int cmd);
        [DllImport("user32.dll")] private static extern int GetSystemMetrics(int index);
        [DllImport("user32.dll")] private static extern int GetWindowLong(IntPtr hwnd, int index);
        [DllImport("user32.dll")] private static extern IntPtr SendMessage(IntPtr hwnd, uint msg, IntPtr wParam, IntPtr lParam);
        [DllImport("user32.dll")] private static extern bool PostMessage(IntPtr hwnd, uint msg, IntPtr wParam, IntPtr lParam);
        [DllImport("user32.dll", CharSet = CharSet.Unicode)] private static extern int GetClassName(IntPtr hwnd, StringBuilder name, int max);
        [DllImport("user32.dll", CharSet = CharSet.Unicode)] private static extern int GetWindowText(IntPtr hwnd, StringBuilder text, int max);
        [DllImport("user32.dll")] private static extern int GetWindowTextLength(IntPtr hwnd);
        [DllImport("dwmapi.dll")] private static extern int DwmGetWindowAttribute(IntPtr hwnd, int attr, out int value, int size);
        [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
        private struct PROCESSENTRY32W
        {
            public uint dwSize, cntUsage, th32ProcessID;
            public IntPtr th32DefaultHeapID;
            public uint th32ModuleID, cntThreads, th32ParentProcessID;
            public int pcPriClassBase;
            public uint dwFlags;
            [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 260)] public string szExeFile;
        }
        [DllImport("kernel32.dll")] private static extern IntPtr CreateToolhelp32Snapshot(uint flags, uint pid);
        [DllImport("kernel32.dll", CharSet = CharSet.Unicode)] private static extern bool Process32FirstW(IntPtr snapshot, ref PROCESSENTRY32W entry);
        [DllImport("kernel32.dll", CharSet = CharSet.Unicode)] private static extern bool Process32NextW(IntPtr snapshot, ref PROCESSENTRY32W entry);
        [DllImport("kernel32.dll")] private static extern bool GetProcessTimes(IntPtr h, out long created, out long exited, out long kernel, out long user);
        [DllImport("kernel32.dll")] private static extern IntPtr OpenProcess(uint access, bool inherit, uint pid);
        [DllImport("kernel32.dll")] private static extern bool CloseHandle(IntPtr h);
        [DllImport("kernel32.dll", CharSet = CharSet.Unicode)] private static extern bool QueryFullProcessImageName(IntPtr h, int flags, StringBuilder name, ref int size);
        [DllImport("kernel32.dll", CharSet = CharSet.Unicode)] private static extern int GetPackageFamilyName(IntPtr h, ref uint len, StringBuilder name);
    }
}
