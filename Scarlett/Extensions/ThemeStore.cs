using Scarlett.Layout;
using Scarlett.Services;
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;

namespace Scarlett.Extensions
{
    /// <summary>What installing an archive would do: add a theme, nothing (it is installed already), or change an installed theme's version.</summary>
    internal enum ImportKind { New, SameArchive, OtherVersion }

    /// <summary>
    /// A checked archive and what installing it would do, for the page to show before it asks to install: the problems,
    /// the theme, and for another version of an installed theme both versions and whether the new one is older.
    /// </summary>
    internal sealed record ImportPlan(ThemeImportResult Check, ImportKind Kind, InstalledTheme? Installed)
    {
        public string? Id => Check.Theme?.Id;

        public string? Name => Check.Theme?.Packages[0].Manifest.Name;

        public string? Version => Check.Theme?.Packages[0].Manifest.Version;

        public bool CanInstall => !Check.HasErrors && Check.Files != null && Kind != ImportKind.SameArchive;

        /// <summary>Whether the archive is an older version than the one installed.</summary>
        public bool IsOlder => Installed != null && Version != null && PackageFolders.CompareVersions(Version, Installed.Current.Version) < 0;
    }

    /// <summary>How a store operation ended.</summary>
    internal enum StoreResult
    {
        Done,
        /// <summary>The archive has errors, or failed its checks again once unpacked.</summary>
        Refused,
        AlreadyInstalled,
        /// <summary>The index changed since the archive was checked; check it again.</summary>
        Stale,
        /// <summary>Official themes can't be removed or rolled back.</summary>
        Official,
        NotInstalled,
        NothingToRollBack,
        NothingPending,
        /// <summary>The disk refused (full, a folder that couldn't be moved): nothing changed.</summary>
        Failed,
    }

    /// <summary>Which theme a start uses, and the theme it fell back from when two starts in a row didn't finish.</summary>
    internal sealed record StartPlan(string ThemeId, string? FellBackFrom);

    /// <summary>A theme as the Themes page lists it.</summary>
    internal sealed record ThemeListing(string Id, string Name, string? Version, bool IsOfficial, string? PreviousVersion);

    /// <summary>
    /// Keeps imported themes under one folder (<c>LocalState\Extensions\</c> in the app; any folder in the tests) as
    /// docs/theme-packages.md, "Where an imported theme is kept", has it: <c>staging\&lt;random&gt;\</c> while an import
    /// is unpacked and checked again, <c>themes\&lt;id&gt;\&lt;version&gt;-&lt;hash&gt;\</c> once installed, the current
    /// and the previous version of each theme and nothing older, and <c>index.json</c> as the one commit point. Imports,
    /// rollbacks, removals and selection changes run one at a time.
    ///
    /// Whatever stops an operation half-way, the index only ever names whole folders: files are unpacked into staging
    /// and flushed, the folder is moved into place whole, and only then is the index written (to a temporary file
    /// moved over the old one). A folder leaves the index before it is deleted. A failure the store sees (a full disk, a
    /// folder that can't be moved, an index that can't be written) undoes what it did and leaves the index as it was;
    /// one it doesn't see (Scarlett ending) leaves staging folders, an unnamed version folder or a temporary index,
    /// which <see cref="CleanUp"/> deletes at the next start.
    /// </summary>
    internal sealed class ThemeStore
    {
        public const string StagingFolder = PackageFolders.StagingFolder, ThemesFolder = "themes", MarkerFile = "start.json";

        /// <summary>How many starts in a row may end before the shell has been up for a while, before the next falls back.</summary>
        public const int MaxUnfinishedStarts = 2;

        // The points an operation passes, for the tests to stop it at.
        internal const string Unpacking = PackageFolders.Unpacking, Unpacked = PackageFolders.Unpacked, Moved = PackageFolders.Moved,
            IndexWritten = PackageFolders.IndexWritten;

        private const string Tag = "[Themes]";

        private readonly object _gate = new();
        private readonly string _root;
        private readonly Func<string, IPackageFiles?> _findOfficial;
        private ThemeIndex _index;
        // This run's start while its marker can still change (see ShellInFront); null when the run wrote no marker, or
        // once the start finished.
        private StartMark? _start;
        /// <summary>This start was set aside (<see cref="SetStartAside"/>): its ten seconds don't clear the marker.</summary>
        private bool _startSetAside;

        /// <summary>
        /// Opens the store in <paramref name="root"/> and reads its index. <paramref name="findOfficial"/> gives the
        /// official themes' files by ID (<see cref="OfficialThemes.In"/> in the app); only official IDs are asked of it.
        /// </summary>
        public ThemeStore(string root, Func<string, IPackageFiles?> findOfficial)
        {
            _root = Path.GetFullPath(root);
            _findOfficial = id => OfficialThemes.IsOfficial(id) ? findOfficial(id) : null;
            _index = ThemeIndex.Read(IndexPath, out var state);
            IndexState = state;
        }

        /// <summary>How the index was found: missing and damaged both mean Scarlett Default.</summary>
        public IndexState IndexState { get; private set; }

        /// <summary>Called at each point an operation passes; the tests stop an operation there.</summary>
        internal Action<string>? Checkpoint { get; set; }

        private string IndexPath => Path.Combine(_root, ThemeIndex.FileName);

        private string ThemeFolder(string id) => Path.Combine(_root, ThemesFolder, id);

        // ── What is installed and selected ───────────────────────────────────

        /// <summary>The index as it stands.</summary>
        public ThemeIndex Index
        {
            get { lock (_gate) return _index; }
        }

        /// <summary>The official themes in their order, then the imported ones by name.</summary>
        public List<ThemeListing> List()
        {
            var listings = new List<ThemeListing>();
            foreach (var id in OfficialThemes.Ids)
            {
                var manifest = ReadManifest(_findOfficial(id));
                listings.Add(new ThemeListing(id, manifest?.Name ?? id, manifest?.Version, true, null));
            }
            ThemeIndex index = Index;
            foreach (var theme in index.Themes.Values.OrderBy(t => t.Name, StringComparer.OrdinalIgnoreCase).ThenBy(t => t.Id, StringComparer.Ordinal))
                listings.Add(new ThemeListing(theme.Id, theme.Name, theme.Current.Version, false, theme.Previous?.Version));
            return listings;
        }

        /// <summary>The theme in use: the selection when it is official or installed, otherwise Scarlett Default.</summary>
        public string SelectedId
        {
            get { lock (_gate) return Resolve(_index.Selected) ?? ThemeLoader.DefaultId; }
        }

        /// <summary>The theme waiting on the Keep theme prompt, if any.</summary>
        public string? PendingId
        {
            get { lock (_gate) return Resolve(_index.Pending); }
        }

        /// <summary>
        /// The imported theme whose current version is on trial, if any: an update of the theme in use, installed for the
        /// Keep theme prompt and not kept yet. Unless it is kept, the version before it is made current again.
        /// </summary>
        public string? TrialId
        {
            get { lock (_gate) return _index.Trial is { } id && _index.Themes.ContainsKey(id) ? id : null; }
        }

        /// <summary>The ID when it is a theme that can be selected (official or installed, never a development one), or null.</summary>
        private string? Resolve(string? id) =>
            id != null && (OfficialThemes.IsOfficial(id) || _index.Themes.ContainsKey(id)) ? id : null;

        /// <summary>A theme's files: an official one's from the app, an imported one's current folder; null for any other ID.</summary>
        public IPackageFiles? Open(string id)
        {
            if (OfficialThemes.IsOfficial(id)) return _findOfficial(id);
            lock (_gate)
                return _index.Themes.TryGetValue(id, out var theme) ? new FolderPackageFiles(Path.Combine(ThemeFolder(id), theme.Current.Folder)) : null;
        }

        /// <summary>An official theme's files, for a loader's bases.</summary>
        public IPackageFiles? FindOfficial(string id) => _findOfficial(id);

        /// <summary>Loads and validates a theme again, as a start does: an imported one may build only on official themes.</summary>
        public ThemeLoadResult Load(string id)
        {
            var files = Open(id);
            if (files == null)
                return new ThemeLoadResult(null, new[] { LayoutProblem.Error(ThemeLoader.ManifestFile, "$", $"The theme \"{id}\" isn't installed.") });
            return ThemeLoader.LoadAndValidate(files, _findOfficial);
        }

        // ── Import ───────────────────────────────────────────────────────────

        /// <summary>Checks an archive and says what installing it would do. Reads nothing to disk.</summary>
        public ImportPlan Check(Stream archive)
        {
            var check = ThemeImport.Check(archive, _findOfficial);
            InstalledTheme? installed = null;
            if (check.Theme?.Id is { } id)
                lock (_gate) _index.Themes.TryGetValue(id, out installed);
            var kind = installed == null ? ImportKind.New
                : check.Files != null && installed.Current.Hash == check.Files.Hash ? ImportKind.SameArchive
                : ImportKind.OtherVersion;
            return new ImportPlan(check, kind, installed);
        }

        /// <summary>
        /// Installs a checked archive: a new theme, or another version of an installed one, which becomes current with the
        /// one it replaces kept as the previous version (the version before that is deleted). The player has been asked
        /// first when <see cref="ImportPlan.Kind"/> is <see cref="ImportKind.OtherVersion"/>. With
        /// <paramref name="onTrial"/>, another version of an installed theme (an update of the theme in use, for the Keep
        /// theme prompt) is noted as on trial in the same write that makes it current (<see cref="TrialId"/>); a new theme
        /// has nothing to go back to and is never on trial. Without it, a trial of this theme ends with this version kept.
        /// </summary>
        public StoreResult Install(ImportPlan plan, bool onTrial = false)
        {
            if (plan.Kind == ImportKind.SameArchive) return StoreResult.AlreadyInstalled;
            if (!plan.CanInstall) return StoreResult.Refused;
            var files = plan.Check.Files!;
            var manifest = plan.Check.Theme!.Packages[0].Manifest;
            string id = manifest.Id!, version = manifest.Version!, name = manifest.Name!;

            lock (_gate)
            {
                _index.Themes.TryGetValue(id, out var installed);
                if (installed != null && installed.Current.Hash == files.Hash) return StoreResult.AlreadyInstalled;
                if ((installed == null) != (plan.Installed == null)) return StoreResult.Stale;
                var now = DateTimeOffset.UtcNow;

                // The archive is the version kept before this one: going back to it needs nothing unpacked.
                if (installed?.Previous is { } kept && kept.Hash == files.Hash)
                    return Commit(WithTrial(_index, id, onTrial, wasInstalled: true).With(installed with { Current = kept with { Imported = now }, Previous = installed.Current }))
                        ? StoreResult.Done : StoreResult.Failed;

                string folder = PackageFolders.VersionFolder(version, files.Hash);
                // Two archives with the same version and the same first eight hex digits: too rare to name apart.
                if (installed != null && (folder == installed.Current.Folder || folder == installed.Previous?.Folder))
                {
                    DebugLogger.Log($"[Themes] {id} {version} not installed: its folder name is taken");
                    return StoreResult.Failed;
                }

                string themeFolder = ThemeFolder(id), target = Path.Combine(themeFolder, folder);
                string staging = Path.Combine(_root, StagingFolder, PackageFolders.RandomName());
                bool moved = false;
                try
                {
                    PackageFolders.Unpack(files, staging, PackageRules.Theme, Checkpoint);
                    Checkpoint?.Invoke(Unpacked);
                    var again = ThemeImport.Validate(new FolderPackageFiles(staging), files.FileNames, _findOfficial);
                    if (again.HasErrors || again.Theme?.Id != id)
                    {
                        DebugLogger.Log($"[Themes] {id} {version} failed its checks once unpacked: {again.Problems.FirstOrDefault()}");
                        DeleteFolder(staging);
                        return StoreResult.Refused;
                    }
                    Directory.CreateDirectory(themeFolder);
                    // A folder of this name the index doesn't name is left from an install that stopped half-way.
                    if (Directory.Exists(target)) Directory.Delete(target, recursive: true);
                    Directory.Move(staging, target);
                    moved = true;
                    Checkpoint?.Invoke(Moved);
                }
                catch (Exception e) when (e is IOException or UnauthorizedAccessException)
                {
                    DebugLogger.Log($"[Themes] {id} {version} not installed: {e.Message}");
                    DeleteFolder(moved ? target : staging);
                    return StoreResult.Failed;
                }

                var updated = new InstalledTheme(id, name, new InstalledVersion(folder, version, files.Hash, now), installed?.Current);
                if (!Commit(WithTrial(_index, id, onTrial, installed != null).With(updated)))
                {
                    DeleteFolder(target);
                    return StoreResult.Failed;
                }
                if (installed?.Previous is { } dropped) DeleteFolder(Path.Combine(themeFolder, dropped.Folder));
                DebugLogger.Log($"[Themes] {id} {version} installed{(onTrial && installed != null ? " on trial" : "")}");
                return StoreResult.Done;
            }
        }

        /// <summary>
        /// The index with the trial an install of <paramref name="id"/> leaves: this theme on trial when asked for and
        /// there is a version to go back to (another theme's trial, which only a prompt that is up could hold, ends as not
        /// kept first); otherwise a trial of this theme ends with the new version kept, and any other trial is left as it is.
        /// </summary>
        private static ThemeIndex WithTrial(ThemeIndex index, string id, bool onTrial, bool wasInstalled)
        {
            if (onTrial && wasInstalled)
                return (index.Trial != null && index.Trial != id ? NotKept(index) : index) with { Trial = id };
            return index.Trial == id ? index with { Trial = null } : index;
        }

        /// <summary>
        /// The index with its trial ended as not kept: the theme on trial has the version before it made current again,
        /// and the trial version kept as the previous one (as <see cref="RollBack"/> does). A trial that can't be rolled
        /// back is only dropped. The index as it is when there is no trial.
        /// </summary>
        private static ThemeIndex NotKept(ThemeIndex index)
        {
            if (index.Trial is not { } id) return index;
            var next = index with { Trial = null };
            return next.Themes.TryGetValue(id, out var theme) && theme.Previous != null
                ? next.With(theme with { Current = theme.Previous, Previous = theme.Current })
                : next;
        }

        // ── Roll back and remove ─────────────────────────────────────────────

        /// <summary>
        /// Makes the kept previous version of a theme current again; the current one is kept as the previous. A trial of
        /// the theme ends with it.
        /// </summary>
        public StoreResult RollBack(string id)
        {
            if (OfficialThemes.IsOfficial(id)) return StoreResult.Official;
            lock (_gate)
            {
                if (!_index.Themes.TryGetValue(id, out var theme)) return StoreResult.NotInstalled;
                if (theme.Previous == null) return StoreResult.NothingToRollBack;
                var next = _index.Trial == id ? _index with { Trial = null } : _index;
                return Commit(next.With(theme with { Current = theme.Previous, Previous = theme.Current })) ? StoreResult.Done : StoreResult.Failed;
            }
        }

        /// <summary>
        /// Removes an imported theme and its folders. When it is the theme in use, the selection goes to Scarlett Default
        /// in the same write (the page applies Scarlett Default first); a pending entry or a trial naming it goes too.
        /// </summary>
        public StoreResult Remove(string id)
        {
            if (OfficialThemes.IsOfficial(id)) return StoreResult.Official;
            lock (_gate)
            {
                if (!_index.Themes.ContainsKey(id)) return StoreResult.NotInstalled;
                var next = _index.Without(id);
                if (next.Selected == id) next = next with { Selected = null };
                if (next.Previous == id) next = next with { Previous = null };
                if (next.Pending == id) next = next with { Pending = null };
                if (next.Trial == id) next = next with { Trial = null };
                if (!Commit(next)) return StoreResult.Failed;
                DeleteFolder(ThemeFolder(id));
                DebugLogger.Log($"[Themes] {id} removed");
                return StoreResult.Done;
            }
        }

        // ── Selection ────────────────────────────────────────────────────────

        /// <summary>
        /// Selects a theme at once (Reset theme, safe mode), the one before it kept as the previous selection. A pending
        /// entry is dropped, and a trial ends as not kept (the version before it is current again), in the same write.
        /// </summary>
        public StoreResult Select(string id)
        {
            lock (_gate)
            {
                if (Resolve(id) == null) return StoreResult.NotInstalled;
                string current = Resolve(_index.Selected) ?? ThemeLoader.DefaultId;
                var next = NotKept(_index) with { Selected = id, Previous = current == id ? _index.Previous : current, Pending = null };
                return Commit(next) ? StoreResult.Done : StoreResult.Failed;
            }
        }

        /// <summary>Notes a theme as pending while the Keep theme prompt is up; the selection stays as it is until it is kept.</summary>
        public StoreResult Propose(string id)
        {
            lock (_gate)
            {
                if (Resolve(id) == null) return StoreResult.NotInstalled;
                return Commit(_index with { Pending = id }) ? StoreResult.Done : StoreResult.Failed;
            }
        }

        /// <summary>The player kept the pending theme: it becomes the selection, and a version on trial stays current.</summary>
        public StoreResult Keep()
        {
            lock (_gate)
            {
                if (Resolve(_index.Pending) is not { } pending) return StoreResult.NothingPending;
                string current = Resolve(_index.Selected) ?? ThemeLoader.DefaultId;
                var next = _index with { Selected = pending, Previous = current == pending ? _index.Previous : current, Pending = null, Trial = null };
                return Commit(next) ? StoreResult.Done : StoreResult.Failed;
            }
        }

        /// <summary>
        /// The player went back, the prompt ran out, or the trial couldn't go on: the pending theme is dropped and a trial
        /// ends as not kept (the version before it is current again), in one write.
        /// </summary>
        public StoreResult GoBack()
        {
            lock (_gate)
            {
                if (_index.Pending == null && _index.Trial == null) return StoreResult.NothingPending;
                return Commit(NotKept(_index) with { Pending = null }) ? StoreResult.Done : StoreResult.Failed;
            }
        }

        // ── Start ────────────────────────────────────────────────────────────

        /// <summary>
        /// Deletes what an operation that stopped half-way left: staging folders, a temporary index, and version folders
        /// the index doesn't name. With a damaged index nothing installed is deleted, so the files are still there if
        /// the index can be mended.
        /// </summary>
        public void CleanUp()
        {
            lock (_gate)
            {
                TryDeleteFile(IndexPath + ".tmp");
                string staging = Path.Combine(_root, StagingFolder);
                foreach (var folder in Folders(staging)) DeleteFolder(folder);
                if (IndexState == IndexState.Corrupt) return;
                foreach (var themeFolder in Folders(Path.Combine(_root, ThemesFolder)))
                {
                    if (!_index.Themes.TryGetValue(Path.GetFileName(themeFolder), out var theme))
                    {
                        DeleteFolder(themeFolder);
                        continue;
                    }
                    foreach (var version in Folders(themeFolder))
                    {
                        string name = Path.GetFileName(version);
                        if (name != theme.Current.Folder && name != theme.Previous?.Folder) DeleteFolder(version);
                    }
                }
            }
        }

        /// <summary>
        /// Decides the theme for this start and notes it in the start marker, which <see cref="ShellInteractive"/>
        /// clears. A pending selection the player never kept is dropped, so the start uses the committed one, and a version
        /// on trial the player never kept gives way to the version before it. When the
        /// marker shows the selected theme's last <see cref="MaxUnfinishedStarts"/> starts all ended before the shell was
        /// up, this start uses the previous selection, or Scarlett Default, and selects it; the plan names the theme it
        /// fell back from so the player can be told. The start counts against the theme until
        /// <see cref="ShellInFront"/> hears the shell came up behind another window.
        /// </summary>
        public StartPlan BeginStart()
        {
            lock (_gate)
            {
                if (_index.Pending != null || _index.Trial != null)
                {
                    var notKept = _index.Trial is { } trial && _index.Themes.TryGetValue(trial, out var onTrial) && onTrial.Previous != null ? onTrial : null;
                    if (Commit(NotKept(_index) with { Pending = null }) && notKept != null)
                        DebugLogger.Log($"[Themes] {notKept.Id} was updated but never kept; back to {notKept.Previous!.Version}");
                }
                string selected = Resolve(_index.Selected) ?? ThemeLoader.DefaultId;
                var (markedTheme, starts) = ReadMarker();
                if (markedTheme == selected && starts >= MaxUnfinishedStarts && selected != ThemeLoader.DefaultId)
                {
                    string fallback = Resolve(_index.Previous) is { } previous && previous != selected ? previous : ThemeLoader.DefaultId;
                    // No previous selection is kept, so a fallback that fails in turn goes to Scarlett Default, not back.
                    Commit(_index with { Selected = fallback, Previous = null, Pending = null });
                    WriteMarker(fallback, 1);
                    _start = new StartMark(fallback, 1, 0);
                    DebugLogger.Log($"[Themes] {selected} didn't finish {starts} starts in a row; starting with {fallback}");
                    return new StartPlan(fallback, selected);
                }
                int before = markedTheme == selected ? starts : 0;
                WriteMarker(selected, before + 1);
                _start = new StartMark(selected, before + 1, before);
                return new StartPlan(selected, null);
            }
        }

        /// <summary>
        /// The shell read whether its window is in front, from the time it is shown. A start counts against its theme
        /// only once Scarlett has been in front during it: one that began behind a game (Scarlett started again after a
        /// crash, or by Xbox mode, while the game kept the screen) never showed the theme, so ending behind it says
        /// nothing about the theme. The first reading behind another window takes this start out of the marker (it holds
        /// the count from before it); the first in front puts it back, and from then on the start counts until
        /// <see cref="ShellInteractive"/> clears the marker. Scarlett ending before the shell is shown still counts: the
        /// marker <see cref="BeginStart"/> wrote stands.
        /// </summary>
        public void ShellInFront(bool inFront)
        {
            lock (_gate)
            {
                if (_start is not { InFront: false } start) return;
                if (inFront)
                {
                    start.InFront = true;
                    if (start.Counted) return;
                    WriteMarker(start.Theme, start.With);
                    start.Counted = true;
                    DebugLogger.Log($"[Themes] Scarlett came to the front: this start counts against {start.Theme} again");
                    return;
                }
                if (!start.Counted) return;
                WriteMarker(start.Theme, start.Without);
                start.Counted = false;
                DebugLogger.Log($"[Themes] this start began behind another window: not counted against {start.Theme}");
            }
        }

        /// <summary>
        /// A theme other than this start's is drawn before the start finished (a preview, or Apply with the Keep theme
        /// prompt): this start is set aside, as one that began behind a game is (<see cref="ShellInFront"/>). The marker
        /// goes back to the count from before it (gone when that was none), so the unfinished starts before this one are
        /// still counted, and a crash while the other theme is on screen counts against no theme. Nothing later puts this
        /// start back or clears the marker for it: <see cref="ShellInteractive"/> leaves it.
        /// </summary>
        public void SetStartAside()
        {
            lock (_gate)
            {
                if (_start is not { } start) return;
                _start = null;
                _startSetAside = true;
                if (start.Without > 0) WriteMarker(start.Theme, start.Without);
                else TryDeleteFile(Path.Combine(_root, MarkerFile));
                DebugLogger.Log($"[Themes] this start is set aside: another theme is drawn before it finished ({start.Without} unfinished before it)");
            }
        }

        /// <summary>The shell has been up long enough: this start finished, so the marker is cleared (unless the start was set aside).</summary>
        public void ShellInteractive()
        {
            lock (_gate)
            {
                if (_startSetAside) return;
                _start = null;
                TryDeleteFile(Path.Combine(_root, MarkerFile));
            }
        }

        private (string? Theme, int Starts) ReadMarker()
        {
            try
            {
                string path = Path.Combine(_root, MarkerFile);
                var info = new FileInfo(path);
                if (!info.Exists || info.Length > 4096) return (null, 0);
                using var document = JsonDocument.Parse(File.ReadAllBytes(path));
                var root = document.RootElement;
                if (root.ValueKind != JsonValueKind.Object) return (null, 0);
                string? theme = root.TryGetProperty("theme", out var t) && t.ValueKind == JsonValueKind.String ? t.GetString() : null;
                int starts = root.TryGetProperty("starts", out var s) && s.ValueKind == JsonValueKind.Number && s.TryGetInt32(out int n) ? Math.Max(0, n) : 0;
                return (theme, starts);
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException or JsonException)
            {
                return (null, 0);
            }
        }

        private void WriteMarker(string theme, int starts)
        {
            try
            {
                Directory.CreateDirectory(_root);
                using var output = new MemoryStream();
                using (var writer = new Utf8JsonWriter(output))
                {
                    writer.WriteStartObject();
                    writer.WriteString("theme", theme);
                    writer.WriteNumber("starts", starts);
                    writer.WriteEndObject();
                }
                File.WriteAllBytes(Path.Combine(_root, MarkerFile), output.ToArray());
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException)
            {
                DebugLogger.Log("[Themes] start marker not written: " + e.Message);
            }
        }

        // ── Files ────────────────────────────────────────────────────────────

        /// <summary>Writes the index; the new one is in effect only when the write went through.</summary>
        private bool Commit(ThemeIndex next)
        {
            try
            {
                Directory.CreateDirectory(_root);
                next.Write(IndexPath, Checkpoint);
                _index = next;
                IndexState = IndexState.Read;
                return true;
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException)
            {
                DebugLogger.Log("[Themes] index not written: " + e.Message);
                TryDeleteFile(IndexPath + ".tmp");
                return false;
            }
        }

        private static IEnumerable<string> Folders(string path) => PackageFolders.Folders(path);

        private static void DeleteFolder(string path) => PackageFolders.DeleteFolder(path, Tag);

        private static void TryDeleteFile(string path) => PackageFolders.TryDeleteFile(path, Tag);

        private static ThemeManifestName? ReadManifest(IPackageFiles? files)
        {
            if (files == null || files.TryRead(ThemeLoader.ManifestFile, LayoutLimits.MaxFileBytes, out var bytes) != PackageRead.Ok) return null;
            var manifest = LayoutParser.ParseManifest(ThemeLoader.ManifestFile, bytes, new List<LayoutProblem>());
            return manifest == null ? null : new ThemeManifestName(manifest.Name, manifest.Version);
        }

        private sealed record ThemeManifestName(string? Name, string? Version);

        /// <summary>
        /// This run's start in the marker: the theme it names, its count with this start and without it, whether the
        /// marker holds this start now, and whether Scarlett has been in front during it.
        /// </summary>
        private sealed class StartMark(string theme, int with, int without)
        {
            public string Theme { get; } = theme;
            public int With { get; } = with;
            public int Without { get; } = without;
            public bool Counted { get; set; } = true;
            public bool InFront { get; set; }
        }
    }
}
