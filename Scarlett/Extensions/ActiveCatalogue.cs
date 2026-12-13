using Scarlett.Services;
using System;
using System.IO;
using System.Threading;
using System.Threading.Tasks;
using Windows.Storage;

namespace Scarlett.Extensions
{
    /// <summary>
    /// The one theme catalogue of the app (docs/theme-packages.md, "Browse themes"): its folder is
    /// <c>LocalState\Catalogue</c>, and it reaches the catalogue over HTTPS. Opened on first use; every call after that
    /// gets the same one. In Debug builds a file named <c>dev-catalogue</c> in LocalState swaps the network for
    /// <see cref="DevCatalogueTransport"/>, with the folder <c>LocalState\Catalogue-dev</c>, so a real saved index is never
    /// mixed with a pretended one.
    /// </summary>
    internal static class ActiveCatalogue
    {
        private static readonly Lazy<ThemeCatalogue> _service = new(Create);

        /// <summary>The catalogue: what is saved, the index fetched, theme files and pictures.</summary>
        public static ThemeCatalogue Service => _service.Value;

        /// <summary>This Scarlett's version, which an entry may need a newer one than.</summary>
        public static Version Scarlett => UpdateCheck.Installed;

        private static ThemeCatalogue Create()
        {
            string local = ApplicationData.Current.LocalFolder.Path;
#if DEBUG
            if (DevCatalogueTransport.FromFile(local) is { } dev) return new ThemeCatalogue(Path.Combine(local, "Catalogue-dev"), dev);
#endif
            return new ThemeCatalogue(Path.Combine(local, "Catalogue"), new HttpCatalogueTransport());
        }
    }

#if DEBUG
    /// <summary>
    /// Development only, Debug builds: the catalogue without the network. A file named <c>dev-catalogue</c> in LocalState
    /// holds <c>offline</c> (every request fails) or the full path of a folder whose files stand in for the catalogue's
    /// origin: <c>&lt;folder&gt;\v1\index.json</c> answers the index's address, and any other address the rules allow maps
    /// to the same relative path under the folder. An address the rules don't allow, or a path that would leave the
    /// folder, gets nothing. Read once, when the catalogue is first used.
    /// </summary>
    internal sealed class DevCatalogueTransport : ICatalogueTransport
    {
        public const string FileName = "dev-catalogue";

        /// <summary>The folder standing in for the origin, with a separator at its end; null when offline.</summary>
        private readonly string? _folder;

        private DevCatalogueTransport(string? folder) => _folder = folder;

        /// <summary>The transport the dev-catalogue file asks for, or null when there is no such file.</summary>
        public static DevCatalogueTransport? FromFile(string localFolder)
        {
            try
            {
                string file = Path.Combine(localFolder, FileName);
                if (!File.Exists(file)) return null;
                string text = File.ReadAllText(file).Trim();
                if (string.Equals(text, "offline", StringComparison.OrdinalIgnoreCase) || !Directory.Exists(text))
                {
                    DebugLogger.Log($"[Dev] catalogue offline{(text.Length > 0 && !string.Equals(text, "offline", StringComparison.OrdinalIgnoreCase) ? " (its folder isn't there)" : "")}");
                    return new DevCatalogueTransport(null);
                }
                string folder = Path.TrimEndingDirectorySeparator(Path.GetFullPath(text)) + Path.DirectorySeparatorChar;
                DebugLogger.Log($"[Dev] catalogue served from {folder}");
                return new DevCatalogueTransport(folder);
            }
            catch (Exception e)
            {
                DebugLogger.Log($"[Dev] catalogue switch not read: {e.Message}");
                return null;
            }
        }

        /// <summary>The file standing in for the address, or null. Progress is reported once, with the file's whole length.</summary>
        public async Task<byte[]?> GetAsync(string url, long maxBytes, CancellationToken token, IProgress<long>? progress = null)
        {
            if (_folder == null || !CatalogueRules.AllowedUrl(url)) return null;
            string relative = url[CatalogueRules.Origin.Length..];
            if (relative.Length == 0 || relative.Contains(':') || relative.StartsWith('/')) return null;
            string path;
            try
            {
                path = Path.GetFullPath(Path.Combine(_folder, relative.Replace('/', Path.DirectorySeparatorChar)));
            }
            catch (Exception) { return null; }
            if (!path.StartsWith(_folder, StringComparison.OrdinalIgnoreCase)) return null;
            try
            {
                var info = new FileInfo(path);
                if (!info.Exists || info.Length > maxBytes) return null;
                byte[] bytes = await File.ReadAllBytesAsync(path, token).ConfigureAwait(false);
                if (bytes.LongLength > maxBytes) return null;
                progress?.Report(bytes.LongLength);
                return bytes;
            }
            catch (OperationCanceledException) { return null; }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException) { return null; }
        }
    }
#endif
}
