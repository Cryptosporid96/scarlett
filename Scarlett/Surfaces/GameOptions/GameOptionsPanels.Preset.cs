using Scarlett.Controls;
using Scarlett.Models;
using Scarlett.Services;
using Scarlett.Services.Library;
using Scarlett.Services.Power;
using System;
using System.Collections.Generic;
using System.Linq;

namespace Scarlett.Surfaces
{
    // ≡ Options' Game preset row opens this: the editor of a game's preset (power, frame rate, display, graphics, system),
    // with copying and resetting. Its rows and what they do are GamePresetEditor's; this draws them on a panel.
    internal sealed partial class GameOptionsPanels
    {
        /// <summary>A Game preset editor was opened, changed or closed: screens showing a game's preset follow (on the UI thread).</summary>
        internal event Action<Game>? GamePresetEdited;

        /// <summary>
        /// The Game preset editor for a game, on the right like ≡ Options' other panels, its cursor on <paramref name="focus"/>
        /// (the switch where this device has no such row). For other screens too (the game page, Home's hero, Settings).
        /// While another app controls performance, presets aren't in force here: the notice that says so, with the offer
        /// to hand performance to Scarlett.
        /// </summary>
        internal void OpenGamePreset(Game g, PresetRow focus = PresetRow.Switch)
        {
            var under = _host.TopPanel as PadPanel;
            if (!GamePresets.InForceHere)
            {
                OpenPresetControlNotice(g, under);
                return;
            }
            var editor = new GamePresetEditor(g);
            var p = new PadPanel(PanelSide.Right, L10n.Get("GamePreset"), g.Name, 440);
            // The list's rows by index (null: a heading), and their shape when built: a change of shape builds them again.
            var rows = new List<PresetRow?>();
            string shape = "";
            string? hintsFor = null;
            // GamePresets.Changed drew the rows again since the last press was done (Refresh). A change made here raises
            // it as it is saved, before the press is done: Done then leaves the rows, and the screens behind (which follow
            // Changed themselves), as they are, rather than drawing them all a second time on every ←/→.
            bool refreshed = false;

            string Shape() => string.Join(",", editor.Rows().Select(x => x.Row?.ToString() ?? x.Section));
            PresetRow? Current() => p.List.Index >= 0 && p.List.Index < rows.Count ? rows[p.List.Index] : null;
            string SwitchDetail() => editor.On ? L10n.Format("GamePresetInForceWhile0", g.Name) : L10n.Format("GamePresetOffDetail0", g.Name);

            void Build(PresetRow at)
            {
                var list = new List<PadRow>();
                int index = 0;
                rows.Clear();
                foreach (var (row, section) in editor.Rows())
                {
                    if (row is not PresetRow r)
                    {
                        list.Add(PadRow.Section(L10n.Get(section!)));
                        rows.Add(null);
                        continue;
                    }
                    if (r == at) index = list.Count;
                    list.Add(Row(r));
                    rows.Add(r);
                }
                shape = Shape();
                hintsFor = null;
                p.List.SetRows(list, index);
                Hints();
            }

            // Values are read live on every refresh; the rows are built again only when which rows there are changed.
            void Refresh()
            {
                if (Shape() != shape)
                {
                    Build(Current() ?? PresetRow.Switch);
                    return;
                }
                int at = rows.IndexOf(PresetRow.Switch);
                if (at >= 0) p.List.SetDetail(at, SwitchDetail());
                p.List.RefreshValues();
            }

            // What a change did: an error as a toast; the preset turned on by it, said (the first change to a game makes
            // its preset, a copy of the normal settings); then the rows as they are now. A change that raised
            // GamePresets.Changed has had them drawn already, and Home's hero, the game page's strip and Settings with
            // them (each follows Changed): only a change that turned the preset on, or read the device again, or didn't
            // raise it is drawn here and told to the screens behind (GamePresetEdited). They are all told once more as the
            // editor closes.
            void Done(GamePresets.PresetChange? change, bool read = false)
            {
                bool drawn = refreshed;
                refreshed = false;
                if (change is not { } c) return;
                if (c.Error != null)
                {
                    _host.ShowToast(c.Error, NoticeKind.Error);
                    return;
                }
                if (c.TurnedOn) _host.ShowToast(L10n.Format("GamePresetOnFor0", g.Name));
                if (read || c.TurnedOn) editor.Read();
                else if (drawn) return;
                Refresh();
                Edited(g);
            }

            PadRow Row(PresetRow r)
            {
                Func<string?> tag = () => editor.Follows(r) ? L10n.Get("GamePresetNormalTag") : null;
                Func<bool> dimmed = () => !editor.On;
                Action<int> step = dir => Done(editor.Step(r, dir));
                Action none = static () => { };
                switch (r)
                {
                    case PresetRow.Switch:
                        return new PadRow
                        {
                            Label = L10n.Get("GamePreset"), Detail = SwitchDetail(), Glyph = "",
                            IsOn = () => editor.On, Invoke = () => Done(editor.Toggle(r), read: true),
                        };
                    case PresetRow.Battery:
                    case PresetRow.Plugged:
                        return new PadRow
                        {
                            Label = L10n.Get(r == PresetRow.Battery ? "OnBattery" : "PluggedIn"),
                            Glyph = r == PresetRow.Battery ? "" : "",
                            Chips = GamePresetEditor.Ways(r).Select(GamePresetText.WayName).ToList(),
                            ChipLit = () => GamePresetEditor.Ways(r).ToList().IndexOf(editor.Way(r)),
                            Value = () => editor.Value(r), Adjust = step, Invoke = none, Tag = tag, Dimmed = dimmed,
                        };
                    case PresetRow.FrameLimit:
                        return new PadRow { Label = L10n.Get("FrameRateLimit"), Glyph = "", Value = () => editor.Value(r), Adjust = step, Invoke = none, Tag = tag, Dimmed = dimmed };
                    case PresetRow.Resolution:
                        return new PadRow { Label = L10n.Get("Resolution"), Glyph = "", Value = () => editor.Value(r), Adjust = step, Invoke = none, Tag = tag, Dimmed = dimmed };
                    case PresetRow.RefreshRate:
                        return new PadRow { Label = L10n.Get("RefreshRate"), Glyph = "", Value = () => editor.Value(r), Adjust = step, Invoke = none, Tag = tag, Dimmed = dimmed };
                    case PresetRow.Rsr:
                        return new PadRow { Label = "RSR", Glyph = "", Value = () => editor.Value(r), Adjust = step, Invoke = () => Done(editor.Toggle(r)), Tag = tag, Dimmed = dimmed };
                    case PresetRow.RsrSharpness:
                        return new PadRow { Label = L10n.Get("RSRSharpness"), Glyph = "", Value = () => editor.Value(r), Adjust = step, Invoke = none, Tag = tag, Dimmed = dimmed };
                    case PresetRow.Fsr4:
                        return new PadRow { Label = L10n.Get("Fsr4Upscaling"), Glyph = "", Value = () => editor.Value(r), Adjust = step, Invoke = () => Done(editor.Toggle(r)), Tag = tag, Dimmed = dimmed };
                    case PresetRow.FrameGen:
                        return new PadRow { Label = L10n.Get("FrameGenerationAFMF"), Glyph = "", Value = () => editor.Value(r), Adjust = step, Invoke = () => Done(editor.Toggle(r)), Tag = tag, Dimmed = dimmed };
                    case PresetRow.CpuBoost:
                        return new PadRow { Label = L10n.Get("CpuBoost"), Glyph = "", Value = () => editor.Value(r), Adjust = step, Invoke = () => Done(editor.Toggle(r)), Tag = tag, Dimmed = dimmed };
                    case PresetRow.FanMode:
                        return new PadRow { Label = L10n.Get("FanMode"), Glyph = "", Value = () => editor.Value(r), Adjust = step, Invoke = none, Tag = tag, Dimmed = dimmed };
                    case PresetRow.CopyFrom:
                        return new PadRow { Label = L10n.Get("GamePresetCopyFrom"), Glyph = "", OpensPage = true, Invoke = () => PickPresetToCopy(g, () => Done(new GamePresets.PresetChange(false), read: true)) };
                    case PresetRow.CopyTo:
                        return new PadRow { Label = L10n.Get("GamePresetCopyTo"), Glyph = "", OpensPage = true, Invoke = () => PickGameToCopyTo(g) };
                    default:
                        return new PadRow
                        {
                            Label = L10n.Get("GamePresetReset"), Detail = L10n.Get("GamePresetResetDetail"), Glyph = "",
                            Invoke = () => _host.Confirm(PanelSide.Right, L10n.Format("GamePresetResetQuestion0", g.Name), L10n.Get("Reset"), () =>
                            {
                                GamePresets.Reset(g);
                                Done(new GamePresets.PresetChange(false), read: true);
                            }),
                        };
                }
            }

            // The hints follow the row the cursor is on: the panel has one hint bar.
            void Hints()
            {
                var r = Current();
                string kind = r == PresetRow.Switch ? "switch"
                    : r is PresetRow row && GamePresetEditor.IsPower(row) ? "power"
                    : r is PresetRow value && GamePresetEditor.HasNormal(value) ? "value"
                    : "action";
                if (kind == hintsFor) return;
                hintsFor = kind;
                switch (kind)
                {
                    case "switch": p.SetHints(("A", L10n.Get("GamePresetTurnOnOff")), ("B", L10n.Get("Back"))); break;
                    case "power": p.SetHints(("←→", L10n.Get("Change")), ("X", L10n.Get("GamePresetWay")), ("Y", L10n.Get("GamePresetUseNormal")), ("B", L10n.Get("Back"))); break;
                    case "value": p.SetHints(("←→", L10n.Get("Change")), ("Y", L10n.Get("GamePresetUseNormal")), ("B", L10n.Get("Back"))); break;
                    default: p.SetHints(("A", L10n.Get("Select")), ("B", L10n.Get("Back"))); break;
                }
            }

            p.ExtraInput = button =>
            {
                if (Current() is not PresetRow r) return false;
                if (button == PadButton.X && GamePresetEditor.IsPower(r)) { Done(editor.CycleWay(r)); return true; }
                if (button == PadButton.Y && GamePresetEditor.HasNormal(r)) { Done(editor.UseNormal(r)); return true; }
                return false;
            };
            p.List.Updated += Hints;
            // A change made elsewhere meanwhile (a switch of preset finished, Command Center): the values as they are now.
            Action changed = () =>
            {
                refreshed = true;
                Refresh();
            };
            GamePresets.Changed += changed;
            // The editor opened from what was last read and reads the device again on a pool thread: what that read
            // brought, when it differs (a row may come or go: Refresh builds them again then, the cursor staying put).
            Action reread = Refresh;
            editor.Updated += reread;
            p.Closed += () =>
            {
                GamePresets.Changed -= changed;
                editor.Updated -= reread;
                under?.List.RefreshValues();
                Edited(g);
            };
            Build(focus);
            _host.OpenPanel(p);
        }

        /// <summary>
        /// A game's preset was changed from its editor (or turned on or off, or copied, elsewhere: Settings → Performance):
        /// Home's hero line follows, and whoever listens.
        /// </summary>
        internal void Edited(Game g)
        {
            _homeSurface.UpdateHeroMeta();
            GamePresetEdited?.Invoke(g);
        }

        /// <summary>
        /// Copy another game's preset into this one: the games with a preset, each with its summary. A copies it in (this
        /// game's preset on, replaced) and goes back to the editor.
        /// </summary>
        private void PickPresetToCopy(Game g, Action copied)
        {
            var p = new PadPanel(PanelSide.Right, L10n.Get("GamePresetCopyFrom"), g.Name, 440);
            var rows = GamePresets.GamesWithPresets(g).Select(other => new PadRow
            {
                Label = other.Name,
                Detail = GamePresetText.RowValue(other),
                Glyph = "",
                Invoke = () =>
                {
                    var change = GamePresets.CopyFrom(g, other);
                    if (change.Error != null) { _host.ShowToast(change.Error, NoticeKind.Error); return; }
                    p.Back?.Invoke();
                    _host.ShowToast(L10n.Format("GamePresetCopiedFrom0", other.Name));
                    copied();
                },
            }).ToList();
            p.List.SetRows(rows);
            p.SetHints(("A", L10n.Get("GamePresetCopyHere")), ("B", L10n.Get("Back")));
            _host.OpenPanel(p);
        }

        /// <summary>
        /// Copy this game's preset to another game of the library (by name). A game that has a preset of its own asks
        /// first, since its preset is replaced. The other game's preset is on afterwards. Also Y on a game in Settings →
        /// Performance's Game presets.
        /// </summary>
        internal void PickGameToCopyTo(Game g)
        {
            var p = new PadPanel(PanelSide.Right, L10n.Get("GamePresetCopyTo"), g.Name, 440);
            var games = PresetGameChoices(g);
            void Copy(Game to)
            {
                var change = GamePresets.CopyTo(g, to);
                if (change.Error != null) { _host.ShowToast(change.Error, NoticeKind.Error); return; }
                _host.ShowToast(L10n.Format("GamePresetCopiedTo0", to.Name));
                Edited(to);
            }
            var rows = games.Select(to => new PadRow
            {
                Label = to.Name,
                Detail = GamePresets.Saved(to) != null ? L10n.Get("GamePresetCopyReplaces") : null,
                Glyph = "",
                Invoke = () =>
                {
                    if (GamePresets.Saved(to) == null)
                    {
                        Copy(to);
                        p.Back?.Invoke();
                        return;
                    }
                    _host.Confirm(PanelSide.Right, L10n.Format("GamePresetReplaceQuestion0", to.Name), L10n.Get("GamePresetReplace"), () =>
                    {
                        Copy(to);
                        p.Back?.Invoke();
                    });
                },
            }).ToList();
            if (rows.Count == 0) rows.Add(new PadRow { Label = L10n.Get("NothingHere"), Enabled = false });
            p.List.SetRows(rows);
            p.SetHints(("A", L10n.Get("GamePresetCopyThere")), ("B", L10n.Get("Back")));
            _host.OpenPanel(p);
        }

        /// <summary>The games of the library a preset can be made for or copied to, by name (apps and hidden games left out).</summary>
        private static List<Game> PresetGameChoices(Game? except) => LibraryService.Games
            .Where(x => !x.IsApp && x.Key != except?.Key && !LibraryService.IsHidden(x))
            .GroupBy(x => x.Key).Select(group => group.First())
            .OrderBy(x => x.Name, StringComparer.CurrentCultureIgnoreCase).ToList();

        /// <summary>
        /// Settings → Performance's "Make a preset for another game": the games of the library without a preset, by name.
        /// A opens the Game preset editor for the one picked (its first change makes the preset).
        /// </summary>
        internal void PickGameForPreset()
        {
            var p = new PadPanel(PanelSide.Right, L10n.Get("GamePresetMakeFor"), L10n.Get("GamePresetPickFromLibrary"), 440);
            var rows = PresetGameChoices(null).Where(x => GamePresets.Saved(x) == null).Select(game => new PadRow
            {
                Label = game.Name,
                Glyph = "\uE7FC",
                Invoke = () =>
                {
                    p.Back?.Invoke();
                    OpenGamePreset(game);
                },
            }).ToList();
            if (rows.Count == 0) rows.Add(new PadRow { Label = L10n.Get("NothingHere"), Enabled = false });
            p.List.SetRows(rows);
            p.SetHints(("A", L10n.Get("Select")), ("B", L10n.Get("Back")));
            _host.OpenPanel(p);
        }

        /// <summary>
        /// Presets aren't in force while another app controls performance (Armoury Crate or Legion Space would fight
        /// them): the notice that says so, the offer to hand performance to Scarlett, and the device's draw now.
        /// </summary>
        private void OpenPresetControlNotice(Game g, PadPanel? under)
        {
            var ac = new PadPanel(PanelSide.Right, L10n.Get("GamePreset"), g.Name, 440);
            ac.List.SetRows(new[]
            {
                new PadRow { Label = PowerService.Oem(L10n.Get("ArmouryCrateIsControllingPerformance")), Enabled = false,
                    Detail = PowerService.Oem(L10n.Get("ArmouryCrateIsControllingPerformanceDescription")) },
                new PadRow { Label = L10n.Get("UseScarlettPerformanceControl"), Glyph = "",
                    Detail = PowerService.Oem(L10n.Get("UseScarlettPerformanceControlDescription")),
                    Invoke = () => { _host.ClosePanel(); _controlSwitch.TogglePowerControl(); } },
                new PadRow { Label = L10n.Get("PowerDrawNow"), Enabled = false, Value = () => PowerService.DeviceDrawEstimate is { } w ? $"{PowerService.DrawNumber(w.Watts, w.Estimated)} W" : L10n.Get("DashPluggedIn") },
            }, 1);
            ac.SetHints(("A", L10n.Get("Select")), ("B", L10n.Get("Back")));
            ac.Closed += () => under?.List.RefreshValues();
            _host.OpenPanel(ac);
        }
    }
}
