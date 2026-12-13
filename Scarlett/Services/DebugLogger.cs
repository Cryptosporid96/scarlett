using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;

namespace Scarlett.Services
{
    /// <summary>
    /// Timestamped trace log, kept in every build so users can attach it to bug reports.
    /// Written to %LOCALAPPDATA%\Scarlett\LaunchTrace.log, which Windows redirects for the packaged app to
    /// %LOCALAPPDATA%\Packages\{family name}\LocalCache\Local\Scarlett\LaunchTrace.log
    /// (Settings → Updates and about → Recent log shows its last lines). At 1 MB the log moves to LaunchTrace.old.log and
    /// starts over, so the two files never take more than about 2 MB.
    /// </summary>
    public static class DebugLogger
    {
        private const long MaxBytes = 1024 * 1024;

        private static readonly string Folder =
            Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Scarlett");
        private static readonly string LogFile = Path.Combine(Folder, "LaunchTrace.log");
        private static readonly string OldFile = Path.Combine(Folder, "LaunchTrace.old.log");

        private static readonly object Gate = new();
        private static long _size = -1;

        // Lines wait here and a pool thread appends them, so callers on the UI thread never wait for the disk.
        private static readonly object QueueGate = new();
        private static readonly Queue<string> Pending = new();
        private static bool _draining;

        static DebugLogger()
        {
            AppDomain.CurrentDomain.ProcessExit += (_, _) => Flush();
        }

        internal static string[] RecentLines()
        {
            Flush();
            lock (Gate) return File.Exists(LogFile) ? File.ReadLines(LogFile).TakeLast(100).ToArray() : Array.Empty<string>();
        }

        public static void Log(string message)
        {
            string line = $"[{DateTime.Now:HH:mm:ss.fff}] {message}\n";
            lock (QueueGate)
            {
                Pending.Enqueue(line);
                if (!_draining)
                {
                    _draining = true;
                    ThreadPool.UnsafeQueueUserWorkItem(_ => Drain(), null);
                }
            }
            // The process may be going down: get the crash on disk now.
            if (message.StartsWith("[CRASH", StringComparison.Ordinal)) Flush();
        }

        /// <summary>Writes everything logged so far before returning.</summary>
        internal static void Flush() => Drain();

        private static void Drain()
        {
            lock (Gate)
            {
                while (true)
                {
                    string text;
                    lock (QueueGate)
                    {
                        if (Pending.Count == 0) { _draining = false; return; }
                        text = string.Concat(Pending);
                        Pending.Clear();
                    }
                    Write(text);
                }
            }
        }

        private static void Write(string text)
        {
            try
            {
                if (_size < 0)
                {
                    Directory.CreateDirectory(Folder);
                    _size = File.Exists(LogFile) ? new FileInfo(LogFile).Length : 0;
                }
                if (_size > MaxBytes)
                {
                    File.Move(LogFile, OldFile, overwrite: true);
                    _size = 0;
                }
                File.AppendAllText(LogFile, text);
                _size += text.Length;
            }
            catch { /* logging must never break the app */ }
        }
    }
}
