using Scarlett.Controls;
using Scarlett.Models;
using Scarlett.Services;
using Scarlett.Services.Library;
using Scarlett.Surfaces.Themes;
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading.Tasks;

namespace Scarlett.Surfaces
{
    // Emulated games: the panel that lists what was found on this device, by platform, and adds it to the library.
    internal sealed partial class AddGamePanels
    {
        /// <summary>
        /// "Add emulated games": the platforms that have games on this device. A on a platform lists its games;
        /// "Add all" takes everything that has an emulator.
        /// </summary>
        internal void OpenAddEmulated()
        {
            bool inSettings = _settings.Active != null;
            string title = L10n.Get("AddEmulatedGames");
            var p = new PadPanel(PanelSide.Full, title, L10n.Get("ChooseAPlatform"), settingsRows: inSettings);
            p.SetHints(("A", L10n.Get("Select")), ("B", L10n.Get("Back")));
            _settings.OpenPage(p, title);

            void Search(bool again)
            {
                p.List.SetRows(new[] { new PadRow { Label = L10n.Get("LookingForEmulatedGames"), Enabled = false } });
                _ = EmulatedLibrary.ScanAsync(again).ContinueWith(t => _dispatcher.TryEnqueue(() =>
                {
                    if (t.IsFaulted)
                    {
                        DebugLogger.Log($"[Emulation] scan failed: {t.Exception?.GetBaseException().Message}");
                        p.List.SetRows(new[] { new PadRow { Label = L10n.Get("EmulatedSearchFailed"), Glyph = "", Invoke = () => Search(true) } });
                        return;
                    }
                    Fill(t.Result, 0);
                }), TaskScheduler.Default);
            }

            void Fill(EmulationScanResult found, int focus)
            {
                var rows = new List<PadRow>();
                var addable = found.Games.Where(g => g.Playable && !EmulatedLibrary.Has(g)).ToList();
                if (found.Games.Count == 0)
                    rows.Add(new PadRow
                    {
                        Label = found.Emulators.Count == 0 ? L10n.Get("NoEmulatorsFound") : L10n.Get("NoEmulatedGamesFound"),
                        Detail = L10n.Get("EmulatedSearchPlaces"), PreviewDetail = L10n.Get("EmulatedSearchPlaces"), Enabled = false,
                    });
                if (addable.Count > 1)
                    rows.Add(new PadRow
                    {
                        Label = L10n.Format("AddAllEmulatedGames", addable.Count), Glyph = "",
                        Detail = L10n.Get("AddAllEmulatedGamesDescription"),
                        Invoke = () => { AddEmulated(addable); Fill(found, p.List.Index); },
                    });
                if (found.Games.Count > 0) rows.Add(PadRow.Section(L10n.Get("Platforms")));
                foreach (var group in found.Games.GroupBy(g => g.Platform).OrderBy(g => g.Key.Name, StringComparer.CurrentCultureIgnoreCase))
                {
                    var platform = group.Key;
                    var games = group.ToList();
                    int inLibrary = games.Count(EmulatedLibrary.Has);
                    string starts = games.FirstOrDefault(g => g.Playable) is { } playable
                        ? L10n.Format("StartsWithEmulator", Emulators.Describe(playable.Emulator))
                        : L10n.Format("NoEmulatorFor", Emulators.Needed(platform));
                    rows.Add(new PadRow
                    {
                        Label = platform.Name,
                        Detail = L10n.Format("EmulatedFoundCount", games.Count, inLibrary) + "  ·  " + starts,
                        PreviewDetail = starts, Glyph = "", OpensPage = inSettings,
                        Invoke = () => OpenAddEmulatedPlatform(platform, games, () => Fill(found, p.List.Index)),
                    });
                }
                rows.Add(PadRow.Section(L10n.Get("Emulators")));
                // Each emulator opens a page with "Add a game": a file you pick, started with that emulator.
                foreach (var emulator in found.Emulators)
                {
                    var installed = emulator;
                    rows.Add(new PadRow
                    {
                        Label = installed.Def.Name, Detail = installed.Exe, PreviewDetail = L10n.Format("AddAGameWith0", installed.Def.Name) + "\n" + installed.Exe,
                        Glyph = "\uE7FC", OpensPage = inSettings,
                        Invoke = () => OpenEmulator(installed, null, found, () => Fill(found, p.List.Index)),
                    });
                }
                foreach (var emulator in EmulatedLibrary.CustomEmulators.ToList())
                {
                    var custom = emulator;
                    rows.Add(new PadRow
                    {
                        Label = custom.Name, Detail = L10n.Get("AddedByYou") + "  ·  " + custom.Exe,
                        PreviewDetail = L10n.Format("AddAGameWith0", custom.Name) + "\n" + custom.Exe,
                        Glyph = "\uE7FC", OpensPage = inSettings,
                        Invoke = () => OpenEmulator(EmulatedLibrary.Installed(custom), custom, found, () => Fill(found, p.List.Index)),
                    });
                }
                rows.Add(new PadRow
                {
                    Label = L10n.Get("AddAnotherEmulator"), Glyph = "\uE710", OpensPage = inSettings,
                    Detail = L10n.Get("AddAnotherEmulatorDescription"),
                    Invoke = () => BrowseForFile(L10n.Get("AddAnotherEmulator"), L10n.Get("ChooseAnEmulatorProgram"),
                        file => Path.GetExtension(file).Equals(".exe", StringComparison.OrdinalIgnoreCase), (exe, browser) =>
                        {
                            var custom = EmulatedLibrary.AddCustomEmulator(exe);
                            browser.Back?.Invoke();
                            Fill(found, p.List.Index);
                            OpenEmulator(EmulatedLibrary.Installed(custom), custom, found, () => Fill(found, p.List.Index));
                        }),
                });
                rows.Add(new PadRow
                {
                    Label = L10n.Get("SearchAgain"), Glyph = "",
                    Detail = found.Emulators.Count == 0 ? L10n.Get("NoEmulatorsFound")
                        : L10n.Format("FoundEmulators", string.Join(", ", found.Emulators.Select(e => e.Def.Name))),
                    Invoke = () => Search(true),
                });
                p.List.SetRows(rows, Math.Clamp(focus, 0, rows.Count - 1));
            }

            Search(again: false);
        }

        /// <summary>
        /// The update screen's (and setup's) "Look for emulated games", once Home is showing: the same panel as the
        /// Library's entry. Not over the welcome tour, which starts on Home for anyone who hasn't finished it and expects
        /// no panel open.
        /// </summary>
        internal void OpenAddEmulatedGames()
        {
            if (_tour.TourActive)
            {
                DebugLogger.Log("[Update] not opening Add emulated games over the welcome tour");
                return;
            }
            OpenAddEmulated();
        }

        /// <summary>First-run setup asked for "Add emulated games" and the welcome tour comes next: open it after the tour.</summary>
        private bool _addEmulatedAfterTour;

        /// <summary>
        /// First-run setup's "Look for emulated games": setup is followed by the welcome tour, so the panel opens when
        /// the tour is finished or skipped (OnWelcomeTourFinished), or straight away if there is no tour. Kept for this run
        /// only: closing Scarlett first drops it, and the panel is in Library → Emulated and Settings.
        /// </summary>
        internal void OpenAddEmulatedGamesAfterTour()
        {
            if (SettingsStore.Data.WelcomeTourCompleted)
            {
                OpenAddEmulatedGames();
                return;
            }
            _addEmulatedAfterTour = true;
            DebugLogger.Log("[Onboarding] Add emulated games opens when the welcome tour is over");
        }

        /// <summary>The welcome tour was finished or skipped: the panel setup asked for opens now.</summary>
        internal void OnWelcomeTourFinished()
        {
            if (_addEmulatedAfterTour)
            {
                _addEmulatedAfterTour = false;
                OpenAddEmulatedGames();
            }
        }

        /// <summary>One platform's games. A adds a game and stays in the list, so several can be added in a row.</summary>
        private void OpenAddEmulatedPlatform(EmuPlatform platform, List<FoundRom> games, Action changed)
        {
            bool inSettings = _settings.Active != null;
            var p = new PadPanel(PanelSide.Full, L10n.Get("AddEmulatedGames"), platform.Name, settingsRows: inSettings);
            p.SetHints(("A", L10n.Get("AddToLibrary")), ("B", L10n.Get("Back")));

            void Fill(int focus)
            {
                var rows = new List<PadRow>();
                var addable = games.Where(g => g.Playable && !EmulatedLibrary.Has(g)).ToList();
                if (addable.Count > 1)
                    rows.Add(new PadRow
                    {
                        Label = L10n.Format("AddAllEmulatedGames", addable.Count), Glyph = "",
                        Invoke = () => { AddEmulated(addable); changed(); Fill(p.List.Index); },
                    });
                rows.Add(PadRow.Section(L10n.Format("EmulatedGamesFound", games.Count)));
                foreach (var game in games)
                {
                    bool added = EmulatedLibrary.Has(game);
                    string detail = added ? L10n.Get("AlreadyInYourLibrary")
                        : game.Playable ? game.Origin + "  ·  " + L10n.Format("StartsWithEmulator", Emulators.Describe(game.Emulator))
                        : L10n.Format("NoEmulatorFor", Emulators.Needed(platform));
                    rows.Add(new PadRow
                    {
                        Label = game.Name, Detail = detail, PreviewDetail = detail + "\n" + game.Path,
                        Glyph = added ? "" : "", Enabled = game.Playable && !added,
                        Invoke = () => { AddEmulated(new[] { game }); changed(); Fill(p.List.Index); },
                    });
                }
                // Opens on the first game, not on "Add all". After a game is added its row is no longer selectable, so
                // focus lands on the next one.
                p.List.SetRows(rows, focus < 0 ? rows.FindIndex(r => r.Header) + 1 : Math.Min(focus, rows.Count - 1));
            }

            Fill(-1);
            _settings.OpenPage(p, platform.Name);
        }

        // ── Games and emulators you add yourself ────────────────────────

        /// <summary>
        /// One emulator: "Add a game" picks a game file that then starts with it. An emulator you added yourself
        /// (<paramref name="custom"/>) also has its launch options here, and can be removed.
        /// </summary>
        private void OpenEmulator(InstalledEmulator emulator, CustomEmulator? custom, EmulationScanResult found, Action changed)
        {
            bool inSettings = _settings.Active != null;
            string name = emulator.Def.Name;
            var p = new PadPanel(PanelSide.Full, name, emulator.Exe, settingsRows: inSettings);
            p.SetHints(("A", L10n.Get("Select")), ("B", L10n.Get("Back")));
            var rows = new List<PadRow>
            {
                new()
                {
                    Label = L10n.Get("AddAGame"), Glyph = "\uE710", OpensPage = inSettings,
                    Detail = L10n.Format("AddAGameWith0", name),
                    Invoke = () => BrowseForFile(L10n.Get("AddAGame"), L10n.Format("AddAGameWith0", name), IsGameFile,
                        (rom, browser) => OpenAddByHand(custom == null ? emulator : EmulatedLibrary.Installed(custom), custom != null, found, rom, browser)),
                },
            };
            if (custom != null)
            {
                rows.Add(new PadRow
                {
                    Label = L10n.Get("LaunchOptions"), Glyph = "\uE756", OpensPage = inSettings,
                    Value = () => custom.Arguments,
                    Detail = L10n.Get("EmulatorLaunchOptionsDescription"),
                    Invoke = () => _textEntry.Edit(L10n.Get("LaunchOptions"), HandAdded.DefaultArguments, custom.Arguments, value =>
                    {
                        EmulatedLibrary.SetArguments(custom, value);
                        p.List.RefreshValues();
                    }),
                });
                rows.Add(new PadRow
                {
                    Label = L10n.Get("RemoveEmulator"), Glyph = "\uE74D",
                    Detail = L10n.Get("RemoveEmulatorDescription"),
                    Invoke = () => _host.Confirm(PanelSide.Right, L10n.Format("Remove0", name), L10n.Get("Remove"), () =>
                    {
                        EmulatedLibrary.RemoveCustomEmulator(custom);
                        // In Settings the confirmation went back to this page; from the Library every panel is closed already.
                        if (inSettings) p.Back?.Invoke();
                        changed();
                    }),
                });
            }
            p.List.SetRows(rows);
            _settings.OpenPage(p, name, emulator.Exe);
        }

        /// <summary>Anything can be a game file except programs and what sits beside games (saves, settings, text).</summary>
        private static bool IsGameFile(string file) =>
            Path.GetExtension(file).ToLowerInvariant() is not (".exe" or ".dll" or ".lnk" or ".url" or ".bat" or ".cmd" or ".txt" or ".ini"
                or ".cfg" or ".json" or ".xml" or ".log" or ".sav" or ".srm" or ".state" or ".png" or ".jpg" or ".jpeg" or ".db" or "");

        /// <summary>
        /// A game file picked for an emulator: its name and system, and for RetroArch the core, each guessed and
        /// changeable, then "Add to Emulated".
        /// </summary>
        private void OpenAddByHand(InstalledEmulator emulator, bool isCustom, EmulationScanResult found, string rom, PadPanel browser)
        {
            bool inSettings = _settings.Active != null;
            bool retroArch = !isCustom && emulator.Def.Id == Emulators.RetroArch;
            string name = RomNames.Clean(rom);
            FoundCore? core = retroArch && HandAdded.GuessCore(rom, found.Cores.Select(c => c.Name).ToList()) is string guess
                ? found.Cores.First(c => c.Name.Equals(guess, StringComparison.OrdinalIgnoreCase)) : null;
            string EmulatorId() => core != null ? $"{Emulators.RetroArch}:{core.Name}" : emulator.Def.Id;
            var platform = HandAdded.GuessPlatform(rom, isCustom ? null : EmulatorId());
            bool platformChosen = false;

            var p = new PadPanel(PanelSide.Full, L10n.Get("AddAGame"), rom, settingsRows: inSettings);
            p.SetHints(("A", L10n.Get("Select")), ("B", L10n.Get("Back")));
            var rows = new List<PadRow>
            {
                new()
                {
                    Label = L10n.Get("GameName"), Glyph = "\uE8AC", Value = () => name, OpensPage = inSettings,
                    Invoke = () => _textEntry.Edit(L10n.Get("GameName"), RomNames.Clean(rom), name, value =>
                    {
                        name = string.IsNullOrWhiteSpace(value) ? RomNames.Clean(rom) : value.Trim();
                        p.List.RefreshValues();
                    }),
                },
                new()
                {
                    Label = L10n.Get("Platform"), Glyph = "\uE7FC", Value = () => platform.Name, OpensPage = inSettings,
                    Detail = L10n.Get("PlatformForArtDescription"),
                    Invoke = () => PickFromList(L10n.Get("Platform"),
                        EmuPlatforms.All.OrderBy(x => x.Name, StringComparer.CurrentCultureIgnoreCase).Append(EmuPlatforms.Other).ToList(),
                        x => x.Name, x => x == platform, picked => { platform = picked; platformChosen = true; p.List.RefreshValues(); }),
                },
            };
            if (retroArch)
                rows.Add(new PadRow
                {
                    Label = L10n.Get("RetroArchCore"), Glyph = "\uE950", OpensPage = inSettings,
                    Value = () => core?.Name ?? L10n.Get("NoRetroArchCores"), Enabled = found.Cores.Count > 0,
                    Detail = L10n.Get("RetroArchCoreDescription"),
                    Invoke = () => PickFromList(L10n.Get("RetroArchCore"), found.Cores, x => x.Name, x => x == core, picked =>
                    {
                        core = picked;
                        if (!platformChosen) platform = HandAdded.GuessPlatform(rom, EmulatorId());
                        p.List.RefreshValues();
                    }),
                });
            rows.Add(new PadRow
            {
                Label = L10n.Get("AddToEmulated"), Glyph = "\uE73E", Enabled = !retroArch || core != null,
                Detail = L10n.Format("AddToEmulatedDescription", emulator.Def.Name),
                Invoke = () =>
                {
                    if (ThemePreview.Holds(PreviewGate.SaveSetting)) return;
                    var command = core != null ? Emulators.Command(core.RetroArch, rom, core.Path) : Emulators.Command(emulator, rom);
                    var game = LibraryService.AddEmulatedByHand(name, platform, rom, EmulatorId(), command);
                    _librarySurface.ShowNext(LibraryViewModel.Emulated);
                    // Back to the emulator's page, past the file browser, ready for the next game.
                    p.Back?.Invoke();
                    browser.Back?.Invoke();
                    _host.ShowToast(L10n.Format("AddedToEmulated", game.Name));
                },
            });
            p.List.SetRows(rows, rows.Count - 1);
            _settings.OpenPage(p, L10n.Get("AddAGame"), rom);
        }

        /// <summary>A short list to pick one thing from; the current one is ticked. Picking goes back.</summary>
        private void PickFromList<T>(string title, IReadOnlyList<T> items, Func<T, string> label, Func<T, bool> current, Action<T> picked)
        {
            bool inSettings = _settings.Active != null;
            var p = new PadPanel(PanelSide.Full, title, "", settingsRows: inSettings);
            p.SetHints(("A", L10n.Get("Select")), ("B", L10n.Get("Back")));
            var rows = items.Select(item => new PadRow
            {
                Label = label(item), Value = () => current(item) ? "✓" : "",
                Invoke = () => { picked(item); p.Back?.Invoke(); },
            }).ToList();
            int focus = 0;
            for (int i = 0; i < items.Count; i++) if (current(items[i])) focus = i;
            p.List.SetRows(rows, focus);
            _settings.OpenPage(p, title);
        }

        /// <summary>
        /// A controller-friendly file browser on one page: drives, then folders and the files <paramref name="accepts"/>
        /// lets through. A on a folder opens it in place, "Up" goes back out, and A on a file hands it to
        /// <paramref name="picked"/> with this page, which the caller closes when it is done with it. It opens in
        /// <paramref name="startIn"/> when that folder exists (Settings → Appearance's theme import opens in Downloads),
        /// otherwise at the drives; <paramref name="pickHint"/> names what A does on a file.
        /// </summary>
        internal void BrowseForFile(string title, string subtitle, Func<string, bool> accepts, Action<string, PadPanel> picked,
            string? startIn = null, string? pickHint = null)
        {
            bool inSettings = _settings.Active != null;
            var p = new PadPanel(PanelSide.Full, title, subtitle, settingsRows: inSettings);
            p.SetHints(("A", pickHint ?? L10n.Get("OpenAdd")), ("B", L10n.Get("Back")));

            void Show(string? folder, string? focusOn = null)
            {
                var rows = new List<PadRow> { PadRow.Section(folder ?? L10n.Get("ThisDevice")) };
                if (folder == null)
                {
                    foreach (var drive in DriveInfo.GetDrives().Where(d => d.IsReady))
                    {
                        string root = drive.RootDirectory.FullName;
                        rows.Add(new PadRow { Label = drive.Name.TrimEnd('\\'), Detail = drive.VolumeLabel, Glyph = "\uEDA2", Invoke = () => Show(root) });
                    }
                }
                else
                {
                    string? parent = Path.GetDirectoryName(Path.TrimEndingDirectorySeparator(folder));
                    rows.Add(new PadRow { Label = L10n.Get("Up"), Glyph = "\uE74A", Invoke = () => Show(parent, folder) });
                    try
                    {
                        foreach (var dir in Directory.EnumerateDirectories(folder).OrderBy(x => x, StringComparer.OrdinalIgnoreCase))
                        {
                            if ((File.GetAttributes(dir) & (FileAttributes.Hidden | FileAttributes.System)) != 0) continue;
                            string path = dir;
                            rows.Add(new PadRow { Label = Path.GetFileName(dir), Glyph = "\uE8B7", Invoke = () => Show(path) });
                        }
                        foreach (var file in Directory.EnumerateFiles(folder).OrderBy(x => x, StringComparer.OrdinalIgnoreCase))
                        {
                            if (!accepts(file) || (File.GetAttributes(file) & (FileAttributes.Hidden | FileAttributes.System)) != 0) continue;
                            string path = file;
                            rows.Add(new PadRow { Label = Path.GetFileName(file), Glyph = "\uE7C3", Invoke = () => picked(path, p) });
                        }
                    }
                    catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
                    {
                        rows.Add(new PadRow { Label = L10n.Get("CanTOpenThisFolder"), Detail = ex.Message, Enabled = false });
                    }
                    if (rows.Count == 2) rows.Add(new PadRow { Label = L10n.Get("NothingToAddHere"), Enabled = false });
                }
                // Coming back up, land on the folder you were in.
                int focus = focusOn == null ? -1 : rows.FindIndex(r => !r.Header && r.Label.Equals(
                    Path.GetFileName(Path.TrimEndingDirectorySeparator(focusOn)) is { Length: > 0 } leaf ? leaf : focusOn.TrimEnd('\\'), StringComparison.OrdinalIgnoreCase));
                p.List.SetRows(rows, focus >= 0 ? focus : Math.Min(1, rows.Count - 1));
            }

            Show(startIn != null && Directory.Exists(startIn) ? startIn : null);
            _settings.OpenPage(p, title, subtitle);
        }

        private void AddEmulated(IReadOnlyCollection<FoundRom> games)
        {
            if (ThemePreview.Holds(PreviewGate.SaveSetting)) return;
            int added = LibraryService.AddEmulated(games);
            if (added == 0) return;
            // Show them where they landed the next time the Library is in view.
            _librarySurface.ShowNext(LibraryViewModel.Emulated);
            _host.ShowToast(added == 1 ? L10n.Format("AddedToEmulated", games.First().Name) : L10n.Format("AddedCountToEmulated", added));
        }
    }
}
