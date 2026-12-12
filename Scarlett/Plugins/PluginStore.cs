using Scarlett.Extensions;
using Scarlett.Layout;
using Scarlett.Services;
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;

namespace Scarlett.Plugins
{
    /// <summary>
    /// A checked plugin archive and what installing it would do, for the page to show before it asks to install: the
    /// problems, the plugin, and for another version of an installed plugin both versions, whether the new one is older,
    /// and whether it asks for more than the one installed.
    /// </summary>
    internal sealed record PluginImportPlan(PluginCheck Check, ImportKind Kind, InstalledPlugin? Installed, PluginManifest? InstalledManifest)
    {
        public PluginManifest? Manifest => Check.Manifest;

        public bool CanInstall => !Check.HasErrors && Check.Files != null && Kind != ImportKind.SameArchive;

        public bool IsOlder => Installed != null && Manifest != null && PackageFolders.CompareVersions(Manifest.Version, Installed.Current.Version) < 0;

        /// <summary>Permissions the new version asks for that the installed one doesn't.</summary>
        public IReadOnlyList<string> NewPermissions => Manifest == null ? Array.Empty<string>()
            : Manifest.Permissions.Except(InstalledManifest?.Permissions ?? Array.Empty<string>()).ToList();

        /// <summary>Sites the new version reaches that the installed one doesn't.</summary>
        public IReadOnlyList<string> NewSites => Manifest == null ? Array.Empty<string>()
            : Manifest.Network.Except(InstalledManifest?.Network ?? Array.Empty<string>()).ToList();
    }

    /// <summary>A plugin ready to run: its manifest, its script, the hash its files were checked against.</summary>
    internal sealed record PluginLoad(PluginManifest Manifest, string Script, string Hash, IPackageFiles Files);

    /// <summary>
    /// Keeps installed plugins under one folder (<c>LocalState\Extensions\plugins\</c> in the app; any folder in the
    /// tests) as docs/plugins.md, "Install, update, roll back, remove", has it, the same way the theme store keeps themes:
    /// <c>staging\&lt;random&gt;\</c> while an import is unpacked and checked again,
    /// <c>&lt;id&gt;\&lt;version&gt;-&lt;hash&gt;\</c> once installed, the current and the previous version of each,
    /// <c>data\&lt;id&gt;.json</c> for each plugin's stored data, and <c>index.json</c> as the one commit point. The index
    /// only ever names whole folders: see <see cref="ThemeStore"/> for how.
    ///
    /// A plugin comes in off. Turning it on needs the player's approval of what it may do and where it may reach, which
    /// the index keeps against the version's payload hash: any other version, an update included, needs approving again,
    /// and a version's files are checked against its hash each time it loads. Operations run one at a time.
    /// </summary>
    internal sealed class PluginStore
    {
        public const string DataFolder = "data";

        private const string Tag = "[Plugins]";

        private readonly object _gate = new();
        private readonly string _root;
        private PluginIndex _index;

        public PluginStore(string root)
        {
            _root = Path.GetFullPath(root);
            _index = PluginIndex.Read(IndexPath, out var state);
            IndexState = state;
        }

        public IndexState IndexState { get; private set; }

        /// <summary>Called at each point an operation passes; the tests stop an operation there.</summary>
        internal Action<string>? Checkpoint { get; set; }

        /// <summary>Raised after any change to the index, on the thread that made it.</summary>
        public event Action? Changed;

        private string IndexPath => Path.Combine(_root, PluginIndex.FileName);

        private string PluginFolder(string id) => Path.Combine(_root, id);

        /// <summary>Where a plugin's stored data is kept.</summary>
        public string DataPath(string id) => Path.Combine(_root, DataFolder, id + ".json");

        public PluginIndex Index
        {
            get { lock (_gate) return _index; }
        }

        /// <summary>The installed plugins by name.</summary>
        public List<InstalledPlugin> List() =>
            Index.Plugins.Values.OrderBy(p => p.Name, StringComparer.OrdinalIgnoreCase).ThenBy(p => p.Id, StringComparer.Ordinal).ToList();

        public InstalledPlugin? Find(string id)
        {
            lock (_gate) return _index.Plugins.TryGetValue(id, out var plugin) ? plugin : null;
        }

        /// <summary>The current version's manifest, read again from its folder, or null when it can't be.</summary>
        public PluginManifest? Manifest(string id)
        {
            var files = Files(id);
            if (files == null || files.TryRead(PluginManifest.FileName, PluginLimits.FileBytes, out var bytes) != PackageRead.Ok) return null;
            return PluginManifest.Parse(bytes, new List<LayoutProblem>());
        }

        private FolderPackageFiles? Files(string id)
        {
            lock (_gate)
                return _index.Plugins.TryGetValue(id, out var plugin) ? new FolderPackageFiles(Path.Combine(PluginFolder(id), plugin.Current.Folder)) : null;
        }

        /// <summary>
        /// Reads an installed plugin to run it: its files checked again as at import, and against the hash the index
        /// holds, so files changed on the disk since aren't what runs under the player's approval.
        /// </summary>
        public PluginLoad? Load(string id, out string? problem)
        {
            string folder;
            InstalledPlugin? plugin;
            lock (_gate)
            {
                if (!_index.Plugins.TryGetValue(id, out plugin))
                {
                    problem = "It isn't installed.";
                    return null;
                }
                folder = Path.Combine(PluginFolder(id), plugin.Current.Folder);
            }
            List<string> names;
            try
            {
                names = PluginPackage.FolderFiles(folder);
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException)
            {
                problem = "Its folder couldn't be read: " + e.Message;
                return null;
            }
            var files = new FolderPackageFiles(folder);
            var check = PluginPackage.Validate(files, names);
            if (check.HasErrors || check.Manifest!.Id != id)
            {
                problem = check.Problems.FirstOrDefault(p => p.IsError)?.Message ?? "Its manifest names another plugin.";
                return null;
            }
            if (check.Hash != plugin.Current.Hash)
            {
                problem = "Its files changed since it was installed. Import it again.";
                return null;
            }
            var script = PluginPackage.ReadScript(files, check.Manifest.Main);
            if (script == null)
            {
                problem = "Its script couldn't be read.";
                return null;
            }
            problem = null;
            return new PluginLoad(check.Manifest, script, check.Hash, files);
        }

        // ── Import ───────────────────────────────────────────────────────────

        /// <summary>Checks an archive and says what installing it would do. Reads nothing to disk.</summary>
        public PluginImportPlan Check(Stream archive)
        {
            var check = PluginPackage.Check(archive);
            var installed = check.Manifest is { } manifest ? Find(manifest.Id) : null;
            var kind = installed == null ? ImportKind.New
                : installed.Current.Hash == check.Hash ? ImportKind.SameArchive
                : ImportKind.OtherVersion;
            return new PluginImportPlan(check, kind, installed, installed == null ? null : Manifest(installed.Id));
        }

        /// <summary>
        /// Installs a checked archive: a new plugin, off, or another version of an installed one, which becomes current
        /// with the one it replaces kept as the previous version. Whether it is on stays as it was, but a version the
        /// player hasn't approved doesn't run until they do.
        /// </summary>
        public StoreResult Install(PluginImportPlan plan)
        {
            if (plan.Kind == ImportKind.SameArchive) return StoreResult.AlreadyInstalled;
            if (!plan.CanInstall) return StoreResult.Refused;
            var files = plan.Check.Files!;
            var manifest = plan.Manifest!;
            string id = manifest.Id, hash = plan.Check.Hash!;

            lock (_gate)
            {
                _index.Plugins.TryGetValue(id, out var installed);
                if (installed != null && installed.Current.Hash == hash) return StoreResult.AlreadyInstalled;
                if ((installed == null) != (plan.Installed == null)) return StoreResult.Stale;
                var now = DateTimeOffset.UtcNow;

                // The archive is the version kept before this one: going back to it needs nothing unpacked, and keeps its approval.
                if (installed?.Previous is { } kept && kept.Hash == hash)
                    return Commit(_index.With(installed with { Name = manifest.Name, Current = kept with { Imported = now }, Previous = installed.Current }))
                        ? StoreResult.Done : StoreResult.Failed;

                string folder = PackageFolders.VersionFolder(manifest.Version, hash);
                if (installed != null && (folder == installed.Current.Folder || folder == installed.Previous?.Folder))
                {
                    DebugLogger.Log($"{Tag} {id} {manifest.Version} not installed: its folder name is taken");
                    return StoreResult.Failed;
                }

                string pluginFolder = PluginFolder(id), target = Path.Combine(pluginFolder, folder);
                string staging = Path.Combine(_root, PackageFolders.StagingFolder, PackageFolders.RandomName());
                bool moved = false;
                try
                {
                    PackageFolders.Unpack(files, staging, PluginPackage.Rules, Checkpoint);
                    Checkpoint?.Invoke(PackageFolders.Unpacked);
                    var again = PluginPackage.Validate(new FolderPackageFiles(staging), files.FileNames);
                    if (again.HasErrors || again.Manifest?.Id != id || again.Hash != hash)
                    {
                        DebugLogger.Log($"{Tag} {id} {manifest.Version} failed its checks once unpacked: {again.Problems.FirstOrDefault()}");
                        DeleteFolder(staging);
                        return StoreResult.Refused;
                    }
                    Directory.CreateDirectory(pluginFolder);
                    if (Directory.Exists(target)) Directory.Delete(target, recursive: true);
                    Directory.Move(staging, target);
                    moved = true;
                    Checkpoint?.Invoke(PackageFolders.Moved);
                }
                catch (Exception e) when (e is IOException or UnauthorizedAccessException)
                {
                    DebugLogger.Log($"{Tag} {id} {manifest.Version} not installed: {e.Message}");
                    DeleteFolder(moved ? target : staging);
                    return StoreResult.Failed;
                }

                var version = new PluginVersion(folder, manifest.Version, hash, now);
                var updated = installed == null
                    ? new InstalledPlugin(id, manifest.Name, version, null, Enabled: false, OffReason: null)
                    : installed with { Name = manifest.Name, Current = version, Previous = installed.Current };
                if (!Commit(_index.With(updated)))
                {
                    DeleteFolder(target);
                    return StoreResult.Failed;
                }
                if (installed?.Previous is { } dropped) DeleteFolder(Path.Combine(pluginFolder, dropped.Folder));
                DebugLogger.Log($"{Tag} {id} {manifest.Version} installed");
                return StoreResult.Done;
            }
        }

        // ── On, off, approval ────────────────────────────────────────────────

        /// <summary>
        /// The player approved what the current version may do, as shown for <paramref name="hash"/>, and turned it on.
        /// Refused as <see cref="StoreResult.Stale"/> when the version changed since the panel was shown.
        /// </summary>
        public StoreResult Approve(string id, string hash)
        {
            lock (_gate)
            {
                if (!_index.Plugins.TryGetValue(id, out var plugin)) return StoreResult.NotInstalled;
                if (plugin.Current.Hash != hash) return StoreResult.Stale;
                var next = plugin with { Current = plugin.Current with { ApprovedHash = hash }, Enabled = true, OffReason = null };
                return Commit(_index.With(next)) ? StoreResult.Done : StoreResult.Failed;
            }
        }

        /// <summary>
        /// Turns a plugin off: by the player (no reason), or by Scarlett with the reason (<see cref="PluginOffReason"/>).
        /// Its approval is kept, so turning it back on asks nothing again.
        /// </summary>
        public StoreResult Disable(string id, string? reason = null)
        {
            lock (_gate)
            {
                if (!_index.Plugins.TryGetValue(id, out var plugin)) return StoreResult.NotInstalled;
                if (!plugin.Enabled && plugin.OffReason == reason) return StoreResult.Done;
                return Commit(_index.With(plugin with { Enabled = false, OffReason = reason })) ? StoreResult.Done : StoreResult.Failed;
            }
        }

        // ── Roll back and remove ─────────────────────────────────────────────

        /// <summary>Makes the kept previous version current again, with the approval it had; the current one is kept as the previous.</summary>
        public StoreResult RollBack(string id)
        {
            lock (_gate)
            {
                if (!_index.Plugins.TryGetValue(id, out var plugin)) return StoreResult.NotInstalled;
                if (plugin.Previous == null) return StoreResult.NothingToRollBack;
                return Commit(_index.With(plugin with { Current = plugin.Previous, Previous = plugin.Current })) ? StoreResult.Done : StoreResult.Failed;
            }
        }

        /// <summary>Removes a plugin, its folders and its stored data. The host has stopped it first.</summary>
        public StoreResult Remove(string id)
        {
            lock (_gate)
            {
                if (!_index.Plugins.ContainsKey(id)) return StoreResult.NotInstalled;
                if (!Commit(_index.Without(id))) return StoreResult.Failed;
                DeleteFolder(PluginFolder(id));
                PackageFolders.TryDeleteFile(DataPath(id), Tag);
                DebugLogger.Log($"{Tag} {id} removed");
                return StoreResult.Done;
            }
        }

        // ── Start ────────────────────────────────────────────────────────────

        /// <summary>
        /// Deletes what an operation that stopped half-way left (staging folders, a temporary index, version folders the
        /// index doesn't name) and the data of plugins no longer installed. With a damaged index nothing is deleted but
        /// staging, so the files are still there if the index can be mended.
        /// </summary>
        public void CleanUp()
        {
            lock (_gate)
            {
                PackageFolders.TryDeleteFile(IndexPath + ".tmp", Tag);
                foreach (var folder in PackageFolders.Folders(Path.Combine(_root, PackageFolders.StagingFolder))) DeleteFolder(folder);
                if (IndexState == IndexState.Corrupt) return;
                foreach (var pluginFolder in PackageFolders.Folders(_root))
                {
                    string name = Path.GetFileName(pluginFolder);
                    if (name is PackageFolders.StagingFolder or DataFolder) continue;
                    if (!_index.Plugins.TryGetValue(name, out var plugin))
                    {
                        DeleteFolder(pluginFolder);
                        continue;
                    }
                    foreach (var version in PackageFolders.Folders(pluginFolder))
                    {
                        string folder = Path.GetFileName(version);
                        if (folder != plugin.Current.Folder && folder != plugin.Previous?.Folder) DeleteFolder(version);
                    }
                }
                try
                {
                    string data = Path.Combine(_root, DataFolder);
                    if (Directory.Exists(data))
                        foreach (var file in Directory.GetFiles(data))
                            if (!_index.Plugins.ContainsKey(Path.GetFileNameWithoutExtension(file)) || !file.EndsWith(".json", StringComparison.Ordinal))
                                PackageFolders.TryDeleteFile(file, Tag);
                }
                catch (Exception e) when (e is IOException or UnauthorizedAccessException)
                {
                    DebugLogger.Log($"{Tag} data not cleaned up: {e.Message}");
                }
            }
        }

        private bool Commit(PluginIndex next)
        {
            try
            {
                Directory.CreateDirectory(_root);
                PackageFolders.WriteIndex(IndexPath, next.ToBytes(), Checkpoint);
                _index = next;
                IndexState = IndexState.Read;
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException)
            {
                DebugLogger.Log($"{Tag} index not written: " + e.Message);
                PackageFolders.TryDeleteFile(IndexPath + ".tmp", Tag);
                return false;
            }
            Changed?.Invoke();
            return true;
        }

        private static void DeleteFolder(string path) => PackageFolders.DeleteFolder(path, Tag);
    }
}
