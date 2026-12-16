using System;
using System.IO;
using System.Security.Cryptography;

namespace Scarlett.Services.FrameLimiter
{
    /// <summary>
    /// Where the library a game loads lives. It ships inside Scarlett's package (Assets\Limiter), and a game can't be
    /// assumed able to read the package's folder, so on first use it is copied to a folder of its own under Scarlett's
    /// local data (the root SettingsStore uses), one per version of Scarlett: a running game keeps the file it loaded
    /// locked, and an update then copies its own beside it instead of over it. Before every load the copy's SHA-256 is
    /// compared with the packaged file's, and copied again when it differs. A build made without the native project has
    /// no packaged file: the limiter is then "not in this build" and does nothing.
    /// </summary>
    internal static class LimiterFiles
    {
        public const string FileName = "ScarlettLimiter64.dll";

        private static string Packaged => Path.Combine(AppContext.BaseDirectory, "Assets", "Limiter", FileName);

        private static bool? _inBuild;
        private static byte[]? _packagedHash;

        /// <summary>The library is packaged with this build (looked at once).</summary>
        public static bool InThisBuild => _inBuild ??= File.Exists(Packaged);

        private static string Folder
        {
            get
            {
                var v = Windows.ApplicationModel.Package.Current.Id.Version;
                return Path.Combine(Windows.Storage.ApplicationData.Current.LocalFolder.Path, "Limiter", $"{v.Major}.{v.Minor}.{v.Build}.{v.Revision}");
            }
        }

        private static byte[] HashOf(string path)
        {
            using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
            return SHA256.HashData(stream);
        }

        /// <summary>
        /// The path a game loads the library from, copied there first when it isn't (or differs from the packaged file),
        /// or null with why not. Off the UI thread, under GameLimiter's lock.
        /// </summary>
        public static (string? Path, string? Error) Prepare()
        {
            if (!InThisBuild) return (null, "not in this build");
            try
            {
                _packagedHash ??= HashOf(Packaged);
                string folder = Folder;
                string target = Path.Combine(folder, FileName);
                if (File.Exists(target) && HashOf(target).AsSpan().SequenceEqual(_packagedHash)) return (target, null);
                Directory.CreateDirectory(folder);
                // Through a temporary file, so a game never finds half a library under the real name.
                string temp = target + ".new";
                File.Copy(Packaged, temp, overwrite: true);
                File.Move(temp, target, overwrite: true);
                if (!HashOf(target).AsSpan().SequenceEqual(_packagedHash)) return (null, "the copy doesn't match the packaged library");
                DebugLogger.Log($"[Limiter] library copied to {folder}");
                return (target, null);
            }
            catch (Exception ex) { return (null, $"the library couldn't be put in place: {ex.GetType().Name} {ex.Message}"); }
        }
    }
}
