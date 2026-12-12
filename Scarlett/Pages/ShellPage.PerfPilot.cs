using Scarlett.Services;
using Scarlett.Surfaces;
using System;
using System.IO;
using System.Linq;
using System.Threading.Tasks;

namespace Scarlett.Pages
{
    // Developer frame-time runs (with LocalState\dev-frame-probe present): writing LocalState\dev-perf-run starts a fixed
    // walk through Home, the tabs, the shelves, panels and the game page, driven through the same controller path as
    // real presses, with each part measured as its own [Frame] segment. It never presses A or anything that launches,
    // installs or changes settings.
    public sealed partial class ShellPage
    {
        private Microsoft.UI.Dispatching.DispatcherQueueTimer? _perfWatch;
        private bool _perfRunning;

        /// <param name="first">The first page: the probe starts (once for the app); a rebuilt page only gives it its context.</param>
        private void StartPerfProbe(bool first)
        {
            Func<string> context = () => $"{ShowingTab.Id}{(_panels.Count > 0 ? " +panel" : "")}{(_gamePage.IsOpen ? " +page" : "")}";
            if (first) FrameProbe.StartIfRequested(context);
            else FrameProbe.UseContext(context);
            if (!FrameProbe.Enabled) return;
            LayoutUpdated += (_, _) => FrameProbe.NoteLayout();
            _perfWatch = DispatcherQueue.CreateTimer();
            _perfWatch.Interval = TimeSpan.FromSeconds(2);
            _perfWatch.Tick += (_, _) =>
            {
                if (_perfRunning) return;
                var flag = Path.Combine(Windows.Storage.ApplicationData.Current.LocalFolder.Path, "dev-perf-run");
                if (!File.Exists(flag)) return;
                // "tabs" in the file: only the tabs, each switch measured on its own. "card": only the menu over Home (the
                // Quick access card), each of its moves measured on its own. "quick": the same card in its own window, as it
                // opens beside a game or over the loading screen (here over Scarlett's window). "cursor": the cursor's walk.
                string mode;
                try { mode = File.ReadAllText(flag).Trim().ToLowerInvariant(); File.Delete(flag); } catch { return; }
                _ = mode switch { "tabs" => RunTabWalkAsync(), "card" => RunCardWalkAsync(quick: false), "quick" => RunCardWalkAsync(quick: true),
                    "cursor" => RunCursorWalkAsync(), _ => RunPerfWalkAsync() };
            };
            _perfWatch.Start();
            Lifetime.Defer(_perfWatch.Stop, "the frame probe's watch");
        }

        private async Task RunPerfWalkAsync()
        {
            // What Scarlett builds ahead while idle (tabs, the menu over Home, Options) is held back during a walk: wait for
            // it first, as a user would have, so the walk measures what they get. At most 60 s.
            // In a VM Windows may not count Scarlett in front, which pauses the warm-up: the walk runs what is left itself,
            // a piece every 50 ms, as the idle timer would.
            _perfWarming = true;
            try
            {
                for (int waited = 0; waited < 60000 && (_warmStep < _views.Length * 2 || _warmMore != null || _warmAgain.Count > 0); waited += 50)
                {
                    WarmNextTab();
                    await Wait(50);
                }
            }
            finally { _perfWarming = false; }
            await Wait(3000); // the menu's own steps run a few frames apart after the shell asked
            _perfRunning = true;
            DebugLogger.Log("[Frame] walk start");
            try
            {
                CloseAllPanels();
                _gamePage.Close();
                ShowTab(_homeSurface);
                await Wait(1500);

                await Seg("home-idle", async () => await Wait(3000));
                await Seg("home-step", async () => { await Press(PadButton.Right, 8, 250); await Press(PadButton.Left, 8, 250); });
                await Seg("home-held", async () => { await Press(PadButton.Right, 10, 95); await Press(PadButton.Left, 10, 95); });

                await Seg("tabs-switch", async () =>
                {
                    for (int i = 0; i < 5; i++) { await Press(PadButton.RB, 1, 900); }
                    ShowTab(_homeSurface);
                    await Wait(900);
                });

                await Seg("library-open", async () => { ShowTab(_librarySurface); await Wait(1500); });
                await Seg("library-held", async () => { await Press(PadButton.Down, 10, 95); await Press(PadButton.Right, 4, 95); await Press(PadButton.Up, 10, 95); });
                await Seg("library-step", async () => { await Press(PadButton.Down, 6, 250); await Press(PadButton.Up, 6, 250); });
                await Seg("library-across", async () => { await Press(PadButton.Right, 5, 250); await Press(PadButton.Left, 5, 250); });
                await Seg("library-rail", async () =>
                {
                    await Press(PadButton.Left, 6, 250); // to the rail
                    await Press(PadButton.Down, 4, 300);
                    await Press(PadButton.Up, 4, 300);
                    await Press(PadButton.Right, 1, 400);
                });
                await Seg("library-back", async () =>
                {
                    // Away and back: what returning to the Library costs once its tab has gone far off.
                    for (int i = 0; i < 3; i++) { await Press(PadButton.LB, 1, 900); await Press(PadButton.RB, 1, 900); }
                });

                if (IsTabVisible(_gamePassSurface))
                {
                    await Seg("gamepass-open", async () => { ShowTab(_gamePassSurface); await Wait(1500); });
                    await Seg("gamepass-shelves", async () => { await Press(PadButton.Down, 6, 250); await Press(PadButton.Up, 6, 250); });
                    await Seg("gamepass-held", async () => { await Press(PadButton.Right, 12, 95); await Press(PadButton.Left, 12, 95); });
                }
                if (IsTabVisible(_storeSurface))
                {
                    await Seg("store-open", async () => { ShowTab(_storeSurface); await Wait(1500); });
                    await Seg("store-shelves", async () => { await Press(PadButton.Down, 5, 250); await Press(PadButton.Up, 5, 250); });
                    await Seg("store-held", async () => { await Press(PadButton.Right, 12, 95); await Press(PadButton.Left, 12, 95); });
                }

                ShowTab(_homeSurface);
                await Wait(1000);
                await Seg("menu-home", async () => { await Press(PadButton.View, 1, 600); await Press(PadButton.Down, 4, 150); await Press(PadButton.RB, 1, 400); await Press(PadButton.Down, 3, 150); await Press(PadButton.B, 1, 600); });
                await Seg("panel-options", async () => { await Press(PadButton.Menu, 1, 600); await Press(PadButton.Down, 4, 150); await Press(PadButton.B, 1, 600); });

                if (_homeSurface.Games.Count > 0)
                {
                    var game = _homeSurface.Games[Math.Min(1, _homeSurface.Games.Count - 1)];
                    await Seg("gamepage", async () =>
                    {
                        for (int i = 0; i < 2; i++)
                        {
                            _gamePage.OpenGame(game);
                            await Wait(1500);
                            await Press(PadButton.Down, 1, 300);
                            await Press(PadButton.Right, 3, 200);
                            await Press(PadButton.Up, 1, 300);
                            await Press(PadButton.B, 1, 1000);
                        }
                    });
                }
                ShowTab(_homeSurface);
                FrameProbe.Segment("idle");
            }
            catch (Exception ex) { DebugLogger.Log($"[Frame] walk failed: {ex}"); }
            finally
            {
                _perfRunning = false;
                DebugLogger.Log("[Frame] walk end");
            }
        }

        /// <summary>
        /// Three times round the tabs with RB and once back with LB, each switch its own segment named after the tab it
        /// lands on ("to-library 2"), so a slow switch shows which tab it was to and on which visit.
        /// </summary>
        private async Task RunTabWalkAsync()
        {
            _perfRunning = true;
            DebugLogger.Log("[Frame] tab walk start");
            try
            {
                CloseAllPanels();
                _gamePage.Close();
                ShowTab(_homeSurface);
                await Wait(1500);
                int shown = 0;
                foreach (var tab in _tabs) if (tab.IsVisible(SettingsStore.Data)) shown++;
                for (int round = 1; round <= 4; round++)
                    for (int i = 0; i < shown; i++)
                    {
                        var button = round == 4 ? PadButton.LB : PadButton.RB;
                        string to = ShellTabs.Step(_tabOrder, SettingsStore.Data, ShowingTab.Id, button == PadButton.RB ? 1 : -1);
                        await Seg($"to-{to} {round}", async () => await Press(button, 1, 900));
                        // What the compositor has for each tab's layer once the switch has settled: only the one
                        // showing may be visible.
                        DebugLogger.Log($"[Frame] layers after to-{to} {round}: {string.Join(", ", _tabs.Select((tab, n) => $"{tab.Id} {_viewFades[n].State}"))}; backdrop {_homeBackdropFade?.State}");
                    }
                ShowTab(_homeSurface);
                FrameProbe.Segment("idle");
            }
            catch (Exception ex) { DebugLogger.Log($"[Frame] tab walk failed: {ex}"); }
            finally
            {
                _perfRunning = false;
                DebugLogger.Log("[Frame] tab walk end");
            }
        }

        /// <summary>
        /// The card over Home, three times: opened, down and up its Game tab's rows, round its tabs with RB (each switch
        /// its own segment, named after the tab it lands on), over the Command Center tiles, and closed. It presses
        /// nothing that changes a setting or starts anything.
        /// </summary>
        /// <param name="quick">The card in its own window (Quick access beside a game), opened over Scarlett's window,
        /// rather than the menu over Home inside it.</param>
        private async Task RunCardWalkAsync(bool quick)
        {
            _perfRunning = true;
            DebugLogger.Log("[Frame] card walk start");
            try
            {
                CloseAllPanels();
                _gamePage.Close();
                ShowTab(_homeSurface);
                await Wait(1500);
                for (int round = 1; round <= 3; round++)
                {
                    if (quick) await Seg($"card-open {round}", async () => await Open(900));
                    else await Seg($"card-open {round}", async () => await Press(PadButton.View, 1, 900));
                    await Seg($"card-rows {round}", async () => { await Press(PadButton.Down, 5, 160); await Press(PadButton.Up, 5, 160); });
                    await Seg($"card-rows-held {round}", async () => { await Press(PadButton.Down, 6, 95); await Press(PadButton.Up, 6, 95); });
                    foreach (var to in new[] { "command", "controller", "system", "game" })
                    {
                        await Seg($"card-to-{to} {round}", async () => await Press(PadButton.RB, 1, 700));
                        if (to == "command")
                            await Seg($"card-tiles {round}", async () => { await Press(PadButton.Down, 3, 160); await Press(PadButton.Right, 1, 160); await Press(PadButton.Up, 3, 160); await Press(PadButton.Left, 1, 160); });
                        if (to == "system")
                            await Seg($"card-system-rows {round}", async () => { await Press(PadButton.Down, 4, 160); await Press(PadButton.Up, 4, 160); });
                    }
                    await Seg($"card-idle {round}", async () => await Wait(2500));
                    await Seg($"card-close {round}", async () => await Press(PadButton.B, 1, 900));
                }
                FrameProbe.Segment("idle");
            }
            catch (Exception ex) { DebugLogger.Log($"[Frame] card walk failed: {ex}"); }
            finally
            {
                _perfRunning = false;
                DebugLogger.Log("[Frame] card walk end");
            }
        }

        /// <summary>
        /// A fixed walk of the cursor, to compare two builds move for move: on Home, the Library, Game Pass and the
        /// Store it presses the directions and B in an order that is the same every run (a fixed seed), with the row on a
        /// game and on the Full library tile, and logs where the cursor is after each press as "[Cursor] n tab press ->
        /// where". It never presses A, X, Y, ≡ or View, so nothing opens, launches or closes.
        /// </summary>
        private async Task RunCursorWalkAsync()
        {
            _perfRunning = true;
            DebugLogger.Log("[Cursor] walk start");
            try
            {
                CloseAllPanels();
                _gamePage.Close();
                uint seed = 20261210;
                int n = 0;
                var buttons = new[] { PadButton.Up, PadButton.Down, PadButton.Left, PadButton.Right, PadButton.Up, PadButton.Down, PadButton.Left, PadButton.Right, PadButton.B };
                async Task Step(PadButton b)
                {
                    OnPad(b);
                    await Task.Delay(140);
                    DebugLogger.Log($"[Cursor] {++n} {ShowingTab.Id} {b} -> {CursorForLog()}");
                }
                async Task Wander(int presses)
                {
                    for (int i = 0; i < presses; i++)
                    {
                        seed = seed * 1664525 + 1013904223;
                        await Step(buttons[(int)((seed >> 16) % (uint)buttons.Length)]);
                    }
                }
                async Task Line(PadButton b, int times) { for (int i = 0; i < times; i++) await Step(b); }

                ShowTab(_homeSurface);
                await Wait(1500);
                DebugLogger.Log($"[Cursor] home at {CursorForLog()}");
                // Straight up to the header and along it, then back down, before wandering.
                await Line(PadButton.Up, 4); await Line(PadButton.Left, 3); await Line(PadButton.Right, 3); await Line(PadButton.Down, 4);
                await Wander(90);
                // The same with the row on the Full library tile, its last.
                ShowTab(_homeSurface);
                await Wait(600);
                await Line(PadButton.Down, 3); await Line(PadButton.Right, 30);
                await Line(PadButton.Up, 3); await Line(PadButton.Down, 3);
                await Wander(60);
                ShowTab(_homeSurface);
                await Wait(600);
                await Line(PadButton.Down, 3); await Line(PadButton.Left, 30);

                foreach (var tab in _tabs.Select(entry => entry.Value.Surface).Where(surface => surface != _homeSurface).ToList())
                {
                    if (!IsTabVisible(tab)) continue;
                    for (int round = 0; round < 2; round++)
                    {
                        ShowTab(tab);
                        await Wait(1500);
                        DebugLogger.Log($"[Cursor] {tab.Id} at {CursorForLog()}");
                        await Line(PadButton.Up, 3); await Line(PadButton.Down, 2); await Line(PadButton.Left, 3); await Line(PadButton.Up, 12);
                        await Line(PadButton.Down, 2); await Line(PadButton.Right, 2);
                        await Wander(50);
                    }
                }
                ShowTab(_homeSurface);
            }
            catch (Exception ex) { DebugLogger.Log($"[Cursor] walk failed: {ex}"); }
            finally
            {
                _perfRunning = false;
                DebugLogger.Log("[Cursor] walk end");
            }
        }

        /// <summary>Where the cursor is, for the walk's log: the frame's region or the tab's, its place, and what the tab has picked.</summary>
        private string CursorForLog()
        {
            var at = _focus.Cursor;
            return $"{(at.InFrame ? "frame:" : "")}{at} pick={ShowingTab.FocusId}";
        }

        private static async Task Seg(string name, Func<Task> body)
        {
            FrameProbe.Segment(name);
            await body();
            FrameProbe.Segment("between");
        }

        private static Task Wait(int ms) => Task.Delay(ms);

        /// <summary>Quick access in its own window over Scarlett's, measured as a press is.</summary>
        private async Task Open(int gapMs)
        {
            FrameProbe.Mark();
            long t = FrameProbe.Stamp();
            OpenQuickMenu(App.MainHwnd, null);
            FrameProbe.AddWorkSince("input", t);
            if (t != 0) FrameProbe.AddPressWork(System.Diagnostics.Stopwatch.GetElapsedTime(t).TotalMilliseconds);
            await Task.Delay(gapMs);
        }

        private async Task Press(PadButton b, int times, int gapMs)
        {
            for (int i = 0; i < times; i++)
            {
                if (_panels.Count == 0 && !_gamePage.IsOpen && b is PadButton.A) return; // never launch anything
                FrameProbe.Mark();
                long t = FrameProbe.Stamp();
                OnPad(b);
                FrameProbe.AddWorkSince("input", t);
                if (t != 0) FrameProbe.AddPressWork(System.Diagnostics.Stopwatch.GetElapsedTime(t).TotalMilliseconds);
                await Task.Delay(gapMs);
            }
        }
    }
}
