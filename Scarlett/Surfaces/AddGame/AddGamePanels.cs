using Microsoft.UI.Dispatching;
using Scarlett.Controls;
using Scarlett.Models;
using Scarlett.Services;
using Scarlett.Services.Library;
using Scarlett.Surfaces.Themes;
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Threading.Tasks;

namespace Scarlett.Surfaces
{
    /// <summary>
    /// Adding to the library by hand: a game or app from the programs installed on this device, from File Explorer's
    /// picker or from the controller's folder browser (≡ Options → Change program picks the same way for one added
    /// before), and emulated games (AddGamePanels.Emulation.cs). Its pages open inside Settings when Settings is open,
    /// otherwise on the shell's panel stack, reached through <see cref="IShellHost"/>; what is added shows on the Library.
    /// </summary>
    internal sealed partial class AddGamePanels
    {
        private readonly IShellHost _host;

        /// <summary>Settings: the pages open inside it while it is open.</summary>
        private readonly SettingsSurface _settings;

        /// <summary>The Library, which shows the section a game was added to.</summary>
        private readonly LibrarySurface _librarySurface;

        /// <summary>The welcome tour: emulated games asked for by setup wait until it is over.</summary>
        private readonly WelcomeTourSurface _tour;

        /// <summary>The page names and launch options are typed on.</summary>
        private readonly TextEntry _textEntry;

        /// <summary>The UI thread, where what was found in the background is shown.</summary>
        private readonly DispatcherQueue _dispatcher = DispatcherQueue.GetForCurrentThread();

        public AddGamePanels(IShellHost host, SettingsSurface settings, LibrarySurface librarySurface, WelcomeTourSurface tour, TextEntry textEntry)
        {
            _host = host;
            _settings = settings;
            _librarySurface = librarySurface;
            _tour = tour;
            _textEntry = textEntry;
        }

        /// <summary>
        /// The programs to add from. With <paramref name="replace"/>, a game or app added by hand, the pick becomes
        /// what that entry starts with instead of a new entry.
        /// </summary>
        internal void OpenAddPicker(bool isApp, Game? replace = null)
        {
            string title = replace != null ? L10n.Get("ChangeProgram") : isApp ? L10n.Get("AddAnApp") : L10n.Get("AddAGame");
            bool inSettings = _settings.Active != null;
            var p = new PadPanel(PanelSide.Full, title, L10n.Get("ChooseAProgram"), settingsRows: inSettings);
            var browse = new PadRow { Label = L10n.Get("BrowseForAProgram"), Detail = L10n.Get("BrowseForAProgramDescription"),
                Glyph = "", Invoke = () => PickProgramFile(isApp, replace) };
            p.List.SetRows(new[]
            {
                browse,
                PadRow.Section(L10n.Get("InstalledPrograms")),
                new PadRow { Label = L10n.Get("LookingForInstalledPrograms"), Enabled = false },
            });
            _settings.OpenPage(p, title);

            _ = Task.Run(ManualLibrary.FindInstalledPrograms).ContinueWith(t => _dispatcher.TryEnqueue(() =>
            {
                var already = ManualLibrary.Entries.Select(e => e.LaunchTarget).ToHashSet(StringComparer.OrdinalIgnoreCase);
                // A Steam shortcut to a Steam game that's installed is already in the library as that game.
                foreach (var g in LibraryService.Games.Where(g => g.Source == GameSource.Steam))
                    already.Add("steam://rungameid/" + g.SourceId);
                var rows = new List<PadRow>
                {
                    browse,
                    PadRow.Section(L10n.Format("InstalledPrograms0", t.Result.Count)),
                };
                foreach (var prog in t.Result)
                {
                    bool added = already.Contains(prog.Target);
                    bool current = replace != null && string.Equals(prog.Target, replace.LaunchTarget, StringComparison.OrdinalIgnoreCase);
                    bool steamShortcut = prog.Group == ManualLibrary.SteamShortcutGroup;
                    rows.Add(new PadRow
                    {
                        Label = prog.Name,
                        Detail = current ? L10n.Get("InUse") : added ? L10n.Get("AlreadyInYourLibrary") : steamShortcut ? L10n.Get("SteamShortcutStartsWithSteamInput") : GroupName(prog.Group),
                        PreviewDetail = $"{GroupName(prog.Group)}\n{prog.Target}",
                        Glyph = prog.Kind == LaunchKind.Aumid ? "" : "",
                        IconOf = prog.Icon,
                        Enabled = !added,
                        Invoke = () => AddProgram(prog.Name, prog.Kind, prog.Target, isApp, replace),
                    });
                }
                p.List.SetRows(rows, focus: inSettings ? 0 : 2);
            }), TaskScheduler.Default);
        }

        /// <summary>A program's group (<see cref="InstalledProgram.Group"/>) in the player's language.</summary>
        private static string GroupName(string group) => group switch
        {
            ManualLibrary.ProgramsGroup => L10n.Get("ProgramGroupPrograms"),
            ManualLibrary.StoreAppsGroup => L10n.Get("ProgramGroupStoreApps"),
            ManualLibrary.WindowsGroup => L10n.Get("ProgramGroupWindows"),
            ManualLibrary.SteamShortcutGroup => L10n.Get("ProgramGroupSteamShortcut"),
            _ => group,
        };

        /// <summary>Pick a program or shortcut with File Explorer's picker (the folder browser is the fallback).</summary>
        private async void PickProgramFile(bool isApp, Game? replace = null)
        {
            if (DeviceProfile.IsLivingRoom)
            {
                OpenFileBrowser(isApp, null, replace);
                return;
            }
            try
            {
                var picker = new Windows.Storage.Pickers.FileOpenPicker
                {
                    SuggestedStartLocation = Windows.Storage.Pickers.PickerLocationId.ComputerFolder,
                    ViewMode = Windows.Storage.Pickers.PickerViewMode.List,
                    CommitButtonText = replace != null ? L10n.Get("UseThisProgram") : isApp ? L10n.Get("AddApp") : L10n.Get("AddGame"),
                };
                foreach (var type in new[] { ".exe", ".lnk", ".url", ".bat", ".cmd" }) picker.FileTypeFilter.Add(type);
                WinRT.Interop.InitializeWithWindow.Initialize(picker, App.MainHwnd);
                var file = await picker.PickSingleFileAsync();
                if (file == null) return; // cancelled
                var path = file.Path;
                var ext = Path.GetExtension(path).ToLowerInvariant();
                string name = Path.GetFileNameWithoutExtension(path);
                if (ext == ".exe")
                {
                    var product = FileVersionInfo.GetVersionInfo(path).ProductName;
                    if (!string.IsNullOrWhiteSpace(product)) name = product.Trim();
                }
                if (ext == ".url" && ManualLibrary.SteamUrl(path) is string steam)
                    AddProgram(name, LaunchKind.Uri, steam, isApp, replace);
                else
                    AddProgram(name, LaunchKind.Exe, path, isApp, replace);
            }
            catch (Exception ex)
            {
                DebugLogger.Log($"[Manual] file picker failed: {ex.Message}");
                OpenFileBrowser(isApp, null, replace);
            }
        }

        private void AddProgram(string name, LaunchKind kind, string target, bool isApp, Game? replace = null)
        {
            // A theme preview adds nothing to the library and changes no game's program (docs/theme-packages.md, section 4).
            if (ThemePreview.Holds(PreviewGate.SaveSetting)) return;
            if (replace != null)
            {
                LibraryService.ChangeManualProgram(replace, kind, target);
                _host.CloseAllPanels(); // LibraryService.Changed lays Home and the Library out again
                // A file by its name ("witcher3.exe"); a Steam shortcut or a Store app by the name it is listed under.
                _host.ShowToast(L10n.Format("Program0NowStartsWith1", replace.Name, kind == LaunchKind.Exe ? Path.GetFileName(target) : name));
                return;
            }
            LibraryService.AddManual(name, kind, target, isApp);
            _host.CloseAllPanels();
            // Show it where it landed.
            _librarySurface.ShowNext(isApp ? LibraryViewModel.Apps : LibraryViewModel.Installed);
            _host.OpenLibrary();
            _host.ShowToast(L10n.Format("Added0To1", name, L10n.Get(isApp ? "Apps" : "Games")));
        }

        /// <summary>Controller-friendly folder browser: drives → folders → .exe files.</summary>
        private void OpenFileBrowser(bool isApp, string? folder, Game? replace = null)
        {
            bool inSettings = _settings.Active != null;
            var rows = new List<PadRow>();
            if (folder == null)
            {
                foreach (var drive in DriveInfo.GetDrives().Where(d => d.IsReady))
                    rows.Add(new PadRow { Label = drive.Name.TrimEnd('\\'), Detail = drive.VolumeLabel,
                        PreviewDetail = drive.RootDirectory.FullName, OpensPage = inSettings,
                        Glyph = "", Invoke = () => OpenFileBrowser(isApp, drive.RootDirectory.FullName, replace) });
            }
            else
            {
                try
                {
                    foreach (var dir in Directory.EnumerateDirectories(folder).OrderBy(x => x, StringComparer.OrdinalIgnoreCase))
                    {
                        var attrs = File.GetAttributes(dir);
                        if ((attrs & (FileAttributes.Hidden | FileAttributes.System)) != 0) continue;
                        var path = dir;
                        rows.Add(new PadRow { Label = Path.GetFileName(dir), PreviewDetail = path, OpensPage = inSettings,
                            Glyph = "", Invoke = () => OpenFileBrowser(isApp, path, replace) });
                    }
                    foreach (var path in Directory.EnumerateFiles(folder).OrderBy(x => x, StringComparer.OrdinalIgnoreCase))
                    {
                        string extension = Path.GetExtension(path).ToLowerInvariant();
                        if (extension is not (".exe" or ".lnk" or ".url" or ".bat" or ".cmd")) continue;
                        if ((File.GetAttributes(path) & (FileAttributes.Hidden | FileAttributes.System)) != 0) continue;
                        var product = extension == ".exe" ? FileVersionInfo.GetVersionInfo(path).ProductName : null;
                        var name = string.IsNullOrWhiteSpace(product) ? Path.GetFileNameWithoutExtension(path) : product.Trim();
                        var steam = extension == ".url" ? ManualLibrary.SteamUrl(path) : null;
                        rows.Add(new PadRow { Label = Path.GetFileName(path), Detail = replace != null ? name : L10n.Get("AddAs") + name + "\"",
                            PreviewDetail = replace != null ? path : L10n.Format("AddAs01", name, path), Glyph = "", IconOf = path,
                            Invoke = () => AddProgram(name, steam == null ? LaunchKind.Exe : LaunchKind.Uri, steam ?? path, isApp, replace) });
                    }
                }
                catch (Exception ex)
                {
                    rows.Add(new PadRow { Label = L10n.Get("CanTOpenThisFolder"), Detail = ex.Message, Enabled = false });
                }
                if (rows.Count == 0) rows.Add(new PadRow { Label = L10n.Get("NothingToAddHere"), Enabled = false });
            }
            var p = new PadPanel(PanelSide.Full, replace != null ? L10n.Get("ChangeProgramBrowse") : isApp ? L10n.Get("AddAnAppBrowse") : L10n.Get("AddAGameBrowse"), folder ?? L10n.Get("ThisDevice"), settingsRows: inSettings);
            p.List.SetRows(rows);
            p.SetHints(("A", replace != null ? L10n.Get("OpenUse") : L10n.Get("OpenAdd")), ("B", L10n.Get("Up")));
            string location = folder == null ? L10n.Get("Browse") : Path.GetFileName(Path.TrimEndingDirectorySeparator(folder));
            if (string.IsNullOrEmpty(location)) location = folder!;
            _settings.OpenPage(p, location, folder);
        }
    }
}
