using Microsoft.UI.Dispatching;
using Scarlett.Models;
using Scarlett.Services;
using Scarlett.Services.Power;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;

namespace Scarlett.Surfaces
{
    /// <summary>
    /// The Game preset editor's model, free of XAML (GameOptionsPanels.Preset draws it): which rows this device has for a
    /// game, each row's value and whether it follows the normal setting, and what ←/→, A, X and Y do on it. Every value
    /// is read live from the game's preset (GamePresets.View): its saved one, on or off, or for a game with none what
    /// turning it on would make, a copy of the normal settings. A change is saved into the preset (turning it on first:
    /// <see cref="GamePresets.PresetChange.TurnedOn"/>), and reaches the device only while that preset is in force.
    /// What the device can be set to (display modes, driver features, fan modes) and the normal settings are taken from
    /// what was last read when the editor opens and again on <see cref="Read"/>, and read again on a pool thread: the
    /// read asks the display for its modes and the graphics driver for its features, tens of milliseconds on a handheld
    /// at a low power limit, which a press on the UI thread must not wait for. <see cref="Updated"/> says when that read
    /// brought something different. Only the very first editor of a run, with nothing read yet, reads on the UI thread.
    /// </summary>
    internal sealed class GamePresetEditor
    {
        public Game Game { get; }
        private PresetChoices _choices = new(null, false, false, false, false, null);
        private PresetValues _normal = new();
        private AmdGraphics.Snapshot? _amd;
        private GamePreset? _unsaved; // what the editor shows for a game with no preset, read once per Read
        /// <summary>The read the values were taken from (GamePresets.LastSeen's Normal: one object per read), null: none.</summary>
        private PresetValues? _seenFrom;
        /// <summary>Read again on a pool thread after taking what was last read (the editor's panel); false: what was last read only (Settings' side pane).</summary>
        private readonly bool _readAgain;
        /// <summary>The UI thread, where a read made on a pool thread is taken in.</summary>
        private readonly DispatcherQueue? _ui;
        /// <summary>Counts the reads started: one that ends after a newer one started is dropped.</summary>
        private int _reads;

        /// <summary>
        /// The device read again on a pool thread brought values different from those shown (a display mode, a driver
        /// feature, the normal settings): the rows follow. On the UI thread.
        /// </summary>
        public event Action? Updated;

        /// <param name="readAgain">
        /// Read the device again on a pool thread as it opens (the editor's panel). False for a view that only shows what
        /// was last read (Settings → Performance's side pane, made as the cursor moves along the games): it never reads
        /// the device and follows newer reads with <see cref="FollowSeen"/>; before the first read it has what every
        /// device has (the power rows), and fills in on the next FollowSeen after it.
        /// </param>
        public GamePresetEditor(Game game, bool readAgain = true)
        {
            Game = game;
            _readAgain = readAgain;
            _ui = DispatcherQueue.GetForCurrentThread();
            Read();
        }

        /// <summary>
        /// What the device can be set to and the normal settings, taken again (the editor opened, or a preset was
        /// switched): what was last read, at once, then read again in the background when the editor reads
        /// (<see cref="Updated"/> if it differs). With nothing read yet this run, the editor's panel reads on the spot so
        /// it opens with every row, as before; Settings' side pane shows the power rows until the first read is in.
        /// </summary>
        public void Read()
        {
            _unsaved = null;
            if (GamePresets.LastSeen() is { } seen) Take(seen.Normal, seen.Choices, Amd());
            else if (_readAgain)
            {
                var read = GamePresets.ReadNow();
                Take(read.Normal, read.Choices, Amd());
                return; // just read: nothing newer to read in the background
            }
            if (_readAgain) ReadInBackground();
        }

        /// <summary>
        /// Settings' side pane: the values of a newer read than the one taken (the summaries read every 10 s while they
        /// are drawn, and an editor's panel reads as it opens), without reading anything. True when they were taken.
        /// </summary>
        public bool FollowSeen()
        {
            if (GamePresets.LastSeen() is not { } seen || ReferenceEquals(seen.Normal, _seenFrom)) return false;
            _unsaved = null;
            Take(seen.Normal, seen.Choices, Amd());
            return true;
        }

        /// <summary>The graphics driver's features as last read (AmdGraphics.LastShown: never a read here); none on a living-room PC.</summary>
        private static AmdGraphics.Snapshot? Amd() => DeviceProfile.IsLivingRoom ? null : AmdGraphics.LastShown;

        /// <summary>The values a read gave, as the rows show them (the normal settings copied: the read's own are shared).</summary>
        private void Take(PresetValues normal, PresetChoices choices, AmdGraphics.Snapshot? amd)
        {
            _seenFrom = normal;
            _normal = normal.Copy();
            _choices = choices;
            _amd = amd;
        }

        /// <summary>
        /// GamePresets.ReadNow on a pool thread (it also refreshes what the summaries and AmdGraphics.LastShown show), taken
        /// in on the UI thread when it is still the newest read and differs from what the rows show; then <see cref="Updated"/>.
        /// </summary>
        private void ReadInBackground()
        {
            if (_ui == null) return;
            int read = ++_reads;
            Task.Run(() =>
            {
                (PresetValues Normal, PresetChoices Choices) now;
                AmdGraphics.Snapshot? amd;
                try
                {
                    now = GamePresets.ReadNow();
                    amd = Amd(); // just read by ReadNow (AmdGraphics.Shown), unless a change held the driver
                }
                catch (Exception ex)
                {
                    DebugLogger.Log($"[GamePreset] editor: reading the device failed: {ex.Message}");
                    return;
                }
                _ui.TryEnqueue(() =>
                {
                    if (read != _reads) return;
                    bool same = SameValues(now.Normal, _normal) && SameChoices(now.Choices, _choices) && Equals(amd, _amd);
                    _seenFrom = now.Normal;
                    if (same) return;
                    _unsaved = null;
                    Take(now.Normal, now.Choices, amd);
                    Updated?.Invoke();
                });
            });
        }

        private static bool SameValues(PresetValues a, PresetValues b) =>
            a.Width == b.Width && a.Height == b.Height && a.RefreshRate == b.RefreshRate && a.Rsr == b.Rsr && a.RsrSharpness == b.RsrSharpness
            && a.Fsr4 == b.Fsr4 && a.FrameGen == b.FrameGen && a.CpuBoost == b.CpuBoost && a.FanMode == b.FanMode;

        private static bool SameChoices(PresetChoices a, PresetChoices b) =>
            a.Rsr == b.Rsr && a.Fsr4 == b.Fsr4 && a.FrameGen == b.FrameGen && a.CpuBoost == b.CpuBoost
            && SameList(a.Modes, b.Modes) && SameList(a.FanModes, b.FanModes);

        private static bool SameList<T>(IReadOnlyList<T>? a, IReadOnlyList<T>? b) => a == null ? b == null : b != null && a.SequenceEqual(b);

        /// <summary>The game's preset is on.</summary>
        public bool On => GamePresets.IsOn(Game);

        /// <summary>The game has a saved preset (on or off): Reset is offered.</summary>
        public bool Saved => GamePresets.Saved(Game) != null;

        /// <summary>Scarlett controls power here: the power rows show.</summary>
        public static bool PowerRows => PowerService.Supported && PowerService.ScarlettControl;

        /// <summary>The preset as the rows show it (see the class).</summary>
        private GamePreset View => GamePresets.Saved(Game) ?? (_unsaved ??= GamePresets.View(Game, _normal));

        /// <summary>Its values as they would apply here: what the device can't be set to now is the normal one.</summary>
        private PresetValues Usable => GamePresets.Usable(View, _choices, _normal);

        // ── Rows ────────────────────────────────────────────────────

        /// <summary>The rows this device has for the game, top to bottom, each section's heading before its rows (null: a heading's key).</summary>
        public IEnumerable<(PresetRow? Row, string? Section)> Rows()
        {
            yield return (PresetRow.Switch, null);
            if (PowerRows)
            {
                yield return (null, "Power");
                yield return (PresetRow.Battery, null);
                yield return (PresetRow.Plugged, null);
            }
            if (HasFrameLimit)
            {
                yield return (null, "GamePresetFrameRate");
                yield return (PresetRow.FrameLimit, null);
            }
            if (_choices.Modes != null)
            {
                yield return (null, "Display");
                yield return (PresetRow.Resolution, null);
                yield return (PresetRow.RefreshRate, null);
            }
            if (_choices.Rsr || _choices.Fsr4 || _choices.FrameGen)
            {
                yield return (null, "Graphics");
                if (_choices.Rsr)
                {
                    yield return (PresetRow.Rsr, null);
                    if (Usable.Rsr ?? _normal.Rsr ?? false) yield return (PresetRow.RsrSharpness, null);
                }
                if (_choices.Fsr4) yield return (PresetRow.Fsr4, null);
                if (_choices.FrameGen) yield return (PresetRow.FrameGen, null);
            }
            if (_choices.CpuBoost || _choices.FanModes != null)
            {
                yield return (null, "System");
                if (_choices.CpuBoost) yield return (PresetRow.CpuBoost, null);
                if (_choices.FanModes != null) yield return (PresetRow.FanMode, null);
            }
            yield return (null, "GamePresetSection");
            if (GamePresets.GamesWithPresets(Game).Count > 0) yield return (PresetRow.CopyFrom, null);
            if (Saved) yield return (PresetRow.CopyTo, null);
            if (Saved) yield return (PresetRow.Reset, null);
        }

        /// <summary>The driver has a frame rate limit (the presets hold one only there).</summary>
        private bool HasFrameLimit => _amd?.FrameLimit.Supported == true;

        /// <summary>The row is a power row (X switches its way).</summary>
        public static bool IsPower(PresetRow row) => row is PresetRow.Battery or PresetRow.Plugged;

        /// <summary>Y sets the row back to the normal setting.</summary>
        public static bool HasNormal(PresetRow row) => GamePresetEdits.ValueRows.Contains(row);

        /// <summary>
        /// The row follows the normal setting now: it was set to (Y), or it holds a value the device can't be set to any
        /// more, which falls back to the normal one. Only with the preset on: off, every row is the preset kept (or the
        /// normal settings, with none).
        /// </summary>
        public bool Follows(PresetRow row)
        {
            if (!On || !HasNormal(row)) return false;
            var view = View;
            if (GamePresetEdits.Follows(view, row)) return true;
            if (IsPower(row)) return false;
            // A value held that the device can't be set to now: the normal one applies.
            return GamePresetEdits.Follows(new GamePreset { FrameLimit = view.FrameLimit, Values = Usable }, row);
        }

        private static PowerSource SourceOf(PresetRow row) => row == PresetRow.Plugged ? PowerSource.Plugged : PowerSource.Battery;

        // ── Values ──────────────────────────────────────────────────

        /// <summary>A power row's way.</summary>
        public PowerWay Way(PresetRow row) => GamePresets.PowerOf(Game, SourceOf(row)).Way;

        /// <summary>The ways a power row's chips show: Battery life on the battery row only.</summary>
        public static IReadOnlyList<PowerWay> Ways(PresetRow row) =>
            row == PresetRow.Battery ? new[] { PowerWay.Manual, PowerWay.Dynamic, PowerWay.BatteryLife } : new[] { PowerWay.Manual, PowerWay.Dynamic };

        /// <summary>The row's value at the right, as it applies (the normal one where it follows it).</summary>
        public string Value(PresetRow row)
        {
            var usable = Usable;
            var view = View;
            switch (row)
            {
                case PresetRow.Switch: return L10n.Get(On ? "On" : "Off");
                case PresetRow.Battery:
                case PresetRow.Plugged:
                {
                    // Dynamic's target as shown everywhere else (DynamicTargetSeen): the exact one asks Windows for the saved
                    // display mode, and the rows are drawn again on every press. ←/→ steps from the exact one (Step).
                    var source = SourceOf(row);
                    return GamePresetText.PowerValue(GamePresets.PowerOf(Game, source), GamePresets.DynamicTargetSeen(Game, source));
                }
                case PresetRow.FrameLimit:
                    return GamePresets.FrameLimitOf(Game) is int fps
                        ? (fps > 0 ? L10n.Format("PowerWayFps0", fps) : L10n.Get("Off"))
                        : (DriverLimit() is var driver && driver > 0 ? L10n.Format("PowerWayFps0", driver) : L10n.Get("Off"));
                case PresetRow.Resolution:
                {
                    var (w, h) = Resolution(usable);
                    return w > 0 ? $"{w} × {h}" : "–";
                }
                case PresetRow.RefreshRate: return (usable.RefreshRate ?? _normal.RefreshRate) is int hz and > 0 ? $"{hz} Hz" : "–";
                case PresetRow.Rsr: return OnOff(usable.Rsr ?? _normal.Rsr);
                case PresetRow.RsrSharpness: return SharpnessText(usable.RsrSharpness ?? _normal.RsrSharpness);
                case PresetRow.Fsr4: return OnOff(usable.Fsr4 ?? _normal.Fsr4);
                case PresetRow.FrameGen: return OnOff(usable.FrameGen ?? _normal.FrameGen);
                case PresetRow.CpuBoost: return OnOff(usable.CpuBoost ?? _normal.CpuBoost);
                case PresetRow.FanMode: return GamePresetText.FanName(usable.FanMode ?? _normal.FanMode) ?? "–";
                default: return "";
            }
        }

        private static string OnOff(bool? on) => on == null ? "–" : L10n.Get(on.Value ? "On" : "Off");

        /// <summary>RSR's sharpness as the in-game menu shows it: a share of the driver's range, "80%".</summary>
        private string SharpnessText(int? sharpness)
        {
            if (sharpness is not int s || _amd?.Rsr is not { } rsr || rsr.Max <= rsr.Min) return sharpness?.ToString() ?? "–";
            return $"{Math.Round(100.0 * (Math.Clamp(s, rsr.Min, rsr.Max) - rsr.Min) / (rsr.Max - rsr.Min)):0}%";
        }

        private (int W, int H) Resolution(PresetValues usable) =>
            usable.Width is int w && usable.Height is int h ? (w, h) : (_normal.Width ?? 0, _normal.Height ?? 0);

        /// <summary>The driver's own frame rate limit as last seen (0: off or unknown).</summary>
        private int DriverLimit() => _amd?.FrameLimit is { Supported: true, On: true } limit ? limit.Fps : 0;

        // ── Changes ─────────────────────────────────────────────────

        /// <summary>←/→ on a row: the next value (watts, target or play time on a power row by its way). Null: nothing to do.</summary>
        public GamePresets.PresetChange? Step(PresetRow row, int dir)
        {
            var usable = Usable;
            switch (row)
            {
                case PresetRow.Battery:
                case PresetRow.Plugged:
                {
                    var source = SourceOf(row);
                    var power = GamePresets.PowerOf(Game, source);
                    switch (power.Way)
                    {
                        case PowerWay.Dynamic:
                        {
                            var (fps, highest) = GamePresets.DynamicTargetOf(Game, source);
                            int next = DynamicTarget.Stepped(fps, dir, highest);
                            return next == fps && !Follows(row) ? null : GamePresets.SetDynamicTarget(Game, source, next);
                        }
                        case PowerWay.BatteryLife:
                        {
                            int next = GamePresetEdits.StepPlayTime(power.PlayMinutes, dir);
                            return next == power.PlayMinutes ? null : GamePresets.SetPlayTime(Game, next);
                        }
                        default:
                        {
                            int next = PowerService.Step(Math.Max(0, power.Watts), dir);
                            return next == power.Watts && !Follows(row) ? null : GamePresets.SetPowerWatts(Game, source, next);
                        }
                    }
                }
                case PresetRow.FrameLimit:
                {
                    int current = GamePresets.FrameLimitOf(Game) ?? DriverLimit();
                    var limit = _amd?.FrameLimit;
                    int hz = usable.RefreshRate ?? _normal.RefreshRate ?? 0;
                    var steps = FrameRateLimits.Steps(limit?.Min ?? 0, limit?.Max ?? 0, hz, current);
                    int next = GamePresetEdits.Stepped(steps, current, dir);
                    return next == current && !Follows(row) ? null : GamePresets.SetFrameLimitFromHome(Game, next);
                }
                case PresetRow.Resolution:
                {
                    var current = Resolution(usable);
                    var list = GamePresetEdits.Resolutions(_choices.Modes ?? Array.Empty<(int, int, int)>(), _normal.Width ?? 0, _normal.Height ?? 0);
                    var next = GamePresetEdits.Stepped(list, current, dir);
                    return next == current && !Follows(row) || next.W <= 0 ? null : GamePresets.SetResolution(Game, next.W, next.H);
                }
                case PresetRow.RefreshRate:
                {
                    var (w, h) = Resolution(usable);
                    int current = usable.RefreshRate ?? _normal.RefreshRate ?? 0;
                    var rates = GamePresetEdits.Rates(_choices.Modes ?? Array.Empty<(int, int, int)>(), w, h);
                    int next = GamePresetEdits.Stepped(rates, current, dir);
                    return next == current && !Follows(row) || next <= 0 ? null : GamePresets.SetRefreshRate(Game, next);
                }
                case PresetRow.RsrSharpness:
                {
                    if (_amd?.Rsr is not { } rsr || rsr.Max <= rsr.Min) return null;
                    int current = usable.RsrSharpness ?? _normal.RsrSharpness ?? rsr.Sharpness;
                    int next = Math.Clamp(current + Math.Sign(dir) * Math.Max(1, (rsr.Max - rsr.Min) / 10), rsr.Min, rsr.Max);
                    return next == current && !Follows(row) ? null : GamePresets.SetRsrSharpness(Game, next);
                }
                case PresetRow.FanMode:
                {
                    var ids = _choices.FanModes;
                    if (ids == null || ids.Count == 0) return null;
                    string current = usable.FanMode ?? _normal.FanMode ?? ids[0];
                    int at = Math.Max(0, ids.ToList().IndexOf(current));
                    int next = Math.Clamp(at + Math.Sign(dir), 0, ids.Count - 1);
                    return next == at && !Follows(row) ? null : GamePresets.SetFanMode(Game, ids[next]);
                }
                case PresetRow.Switch:
                case PresetRow.Rsr:
                case PresetRow.Fsr4:
                case PresetRow.FrameGen:
                case PresetRow.CpuBoost:
                    return Toggle(row);
                default:
                    return null;
            }
        }

        /// <summary>A on a switch row (or ←/→ there): Game preset, RSR, FSR 4, AFMF or CPU boost the other way.</summary>
        public GamePresets.PresetChange? Toggle(PresetRow row)
        {
            var usable = Usable;
            return row switch
            {
                PresetRow.Switch => GamePresets.SetOnFromHome(Game, !On),
                PresetRow.Rsr => GamePresets.SetRsr(Game, !(usable.Rsr ?? _normal.Rsr ?? false)),
                PresetRow.Fsr4 => GamePresets.SetFsr4(Game, !(usable.Fsr4 ?? _normal.Fsr4 ?? false)),
                PresetRow.FrameGen => GamePresets.SetFrameGen(Game, !(usable.FrameGen ?? _normal.FrameGen ?? false)),
                PresetRow.CpuBoost => GamePresets.SetCpuBoost(Game, !(usable.CpuBoost ?? _normal.CpuBoost ?? false)),
                _ => null,
            };
        }

        /// <summary>
        /// X on a power row: the next way, Manual → Dynamic → Battery life → Manual, as on the Command Center tile
        /// (PowerWays.Next: Dynamic only with the frame counter set up, Battery life on battery only). With nothing to
        /// switch to, the reason as an error.
        /// </summary>
        public GamePresets.PresetChange? CycleWay(PresetRow row) => CycleWay(Game, row);

        /// <summary>
        /// X on a power row of <paramref name="game"/>'s preset, from any screen (the editor, the game page's strip): the
        /// next way, as <see cref="CycleWay(PresetRow)"/> says. Reads nothing from the device.
        /// </summary>
        public static GamePresets.PresetChange? CycleWay(Game game, PresetRow row)
        {
            if (!IsPower(row)) return null;
            if (!PowerRows) return new GamePresets.PresetChange(false, PowerService.Oem(L10n.Get("ArmouryCrateControlSwitchScarlettPerformance2")));
            var source = SourceOf(row);
            var now = GamePresets.PowerOf(game, source).Way;
            var next = PowerWays.Next(now, source == PowerSource.Battery, GamePresets.DynamicOffered());
            if (next == now) return new GamePresets.PresetChange(false, L10n.Get("PowerWayNeedsFrameCounter"));
            return GamePresets.SetPowerWay(game, source, next);
        }

        /// <summary>Y: the row follows the normal setting.</summary>
        public GamePresets.PresetChange? UseNormal(PresetRow row) =>
            HasNormal(row) && !(On && GamePresetEdits.Follows(View, row)) ? GamePresets.UseNormal(Game, row) : null;
    }
}
