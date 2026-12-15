using System;
using System.Collections.Generic;
using System.Runtime.InteropServices;
using System.Threading;
using System.Threading.Tasks;

namespace Scarlett.Services.Library
{
    /// <summary>
    /// The icon Windows shows for a program or a shortcut, as pixels, asked of the shell itself. Windows' storage
    /// classes refuse files outside the folders a packaged app is given ("Access is denied" for a shortcut in the
    /// Start menu), which left every app added from the Start menu without an icon; the shell has no such rule.
    /// </summary>
    internal static class ShellIcon
    {
        /// <summary>
        /// An icon as BGRA pixels, top row first. The alpha is straight, not premultiplied: measured on the shell's
        /// icons for a handful of programs and shortcuts, colours in soft edges are often larger than their alpha.
        /// </summary>
        internal readonly record struct Pixels(byte[] Data, int Width, int Height);

        /// <summary>
        /// The icon of a file, about <paramref name="size"/> pixels square, or null when the shell has none. Runs on a
        /// thread of its own: the shell's icon code expects a single-threaded apartment, and may take a moment.
        /// </summary>
        public static Task<Pixels?> GetAsync(string path, int size)
        {
            var done = new TaskCompletionSource<Pixels?>(TaskCreationOptions.RunContinuationsAsynchronously);
            var thread = new Thread(() =>
            {
                try { done.SetResult(Get(path, size)); }
                catch (Exception ex) { done.SetException(ex); }
            })
            { IsBackground = true, Name = "ShellIcon" };
            thread.SetApartmentState(ApartmentState.STA);
            thread.Start();
            return done.Task;
        }

        /// <summary>A queued read's result: the icon (null when the shell has none), or Cancelled (the list closed first).</summary>
        internal readonly record struct Queued(Pixels? Icon, bool Cancelled);

        /// <summary>How long one queued read may take before the queue goes on without it (a shortcut to an offline drive).</summary>
        private static readonly TimeSpan ReadLimit = TimeSpan.FromSeconds(2);

        /// <summary>
        /// The same for a list's rows, exactly <paramref name="size"/> pixels square, read one after another on one thread
        /// (<see cref="RowIconQueue{T}"/>: the newest list first, each list's rows from its top), so a list of a few hundred
        /// programs fills in without a thread each. <see cref="Cancel"/> drops an owner's reads that haven't started. A read
        /// that takes longer than <see cref="ReadLimit"/> gives no icon, and a new thread takes the rest of the queue; the
        /// stuck one is left to finish on its own. Never throws: an item the shell can't read gives no icon.
        /// </summary>
        public static Task<Queued> QueueAsync(string path, int size, object owner)
        {
            var done = new TaskCompletionSource<Queued>(TaskCreationOptions.RunContinuationsAsynchronously);
            lock (Waiting)
            {
                Waiting.Add(owner, new Read(path, size, done));
                if (!_working) StartWorker();
            }
            return done.Task;
        }

        /// <summary>Drops the reads of <paramref name="owner"/> (a list that closed) that haven't started: each gives Cancelled.</summary>
        public static void Cancel(object owner)
        {
            List<Read> dropped;
            lock (Waiting) dropped = Waiting.Drop(owner);
            foreach (var read in dropped) read.Done.TrySetResult(new Queued(null, Cancelled: true));
        }

        private sealed record Read(string Path, int Size, TaskCompletionSource<Queued> Done);

        private static readonly RowIconQueue<Read> Waiting = new();
        private static bool _working;
        /// <summary>The thread that works the queue now; one left behind on a stuck read finds it changed and stops.</summary>
        private static int _worker;
        /// <summary>The read under way, and since when (Environment.TickCount64).</summary>
        private static Read? _current;
        private static long _currentSince;
        private static Timer? _watch;

        /// <summary>Under the lock: a new thread for the queue, and the watch over it.</summary>
        private static void StartWorker()
        {
            _working = true;
            int id = ++_worker;
            var thread = new Thread(() => WorkThrough(id)) { IsBackground = true, Name = "ShellIcons" };
            thread.SetApartmentState(ApartmentState.STA);
            thread.Start();
            _watch ??= new Timer(_ => Watch());
            _watch.Change(500, 500);
        }

        /// <summary>The queue's thread: ends when the queue is empty (the next request starts another), or when it was left behind.</summary>
        private static void WorkThrough(int id)
        {
            while (true)
            {
                Read next;
                lock (Waiting)
                {
                    if (id != _worker) return;
                    if (!Waiting.TryTake(out next))
                    {
                        _working = false;
                        _current = null;
                        _watch?.Change(Timeout.Infinite, Timeout.Infinite);
                        return;
                    }
                    _current = next;
                    _currentSince = Environment.TickCount64;
                }
                Pixels? icon = null;
                try { icon = Get(next.Path, next.Size, biggerIsFine: false); }
                catch (Exception ex) { DebugLogger.Log($"[Art] icon of {next.Path} failed: {ex.Message}"); }
                lock (Waiting)
                {
                    if (id != _worker) return; // given up on (Watch): its result is already out
                    _current = null;
                }
                next.Done.TrySetResult(new Queued(icon, Cancelled: false));
            }
        }

        /// <summary>Twice a second while the queue works: a read past <see cref="ReadLimit"/> gives no icon, and a new thread goes on.</summary>
        private static void Watch()
        {
            Read? stuck;
            lock (Waiting)
            {
                if (_current == null || Environment.TickCount64 - _currentSince < ReadLimit.TotalMilliseconds) return;
                stuck = _current;
                _current = null;
                StartWorker(); // also moves _worker on, so the stuck thread stops when its read returns
            }
            DebugLogger.Log($"[Art] icon of {stuck.Path} took over {ReadLimit.TotalSeconds:0} s; going on without it");
            stuck.Done.TrySetResult(new Queued(null, Cancelled: false));
        }

        private static Pixels? Get(string path, int size, bool biggerIsFine = true)
        {
            var id = typeof(IShellItemImageFactory).GUID;
            if (SHCreateItemFromParsingName(path, IntPtr.Zero, ref id, out var factory) < 0 || factory == null) return null;
            IntPtr bitmap = IntPtr.Zero;
            try
            {
                // The icon, never a preview of the file's contents. A tile takes a larger one than asked for gladly;
                // a row wants its size exactly (a few hundred icons at 256 pixels would be a lot to keep).
                if (factory.GetImage(new SIZE { cx = size, cy = size }, 0x4 /* SIIGBF_ICONONLY */ | (biggerIsFine ? 0x1 /* SIIGBF_BIGGERSIZEOK */ : 0), out bitmap) < 0
                    || bitmap == IntPtr.Zero) return null;
                if (GetObject(bitmap, Marshal.SizeOf<BITMAP>(), out BITMAP info) == 0 || info.bmWidth <= 0 || info.bmHeight == 0) return null;
                int width = info.bmWidth, height = Math.Abs(info.bmHeight);
                var header = new BITMAPINFOHEADER
                {
                    biSize = (uint)Marshal.SizeOf<BITMAPINFOHEADER>(),
                    biWidth = width,
                    biHeight = -height, // top row first
                    biPlanes = 1,
                    biBitCount = 32,
                };
                var data = new byte[width * height * 4];
                IntPtr screen = GetDC(IntPtr.Zero);
                try
                {
                    if (GetDIBits(screen, bitmap, 0, (uint)height, data, ref header, 0 /* DIB_RGB_COLORS */) == 0) return null;
                }
                finally { ReleaseDC(IntPtr.Zero, screen); }
                // An old icon without transparency comes back with every alpha at zero: it is opaque, not invisible.
                bool anyAlpha = false;
                for (int i = 3; i < data.Length && !anyAlpha; i += 4) anyAlpha = data[i] != 0;
                if (!anyAlpha)
                    for (int i = 3; i < data.Length; i += 4) data[i] = 0xFF;
                // Nothing shows through a fully clear pixel, whatever colour it was left with.
                else
                    for (int i = 0; i < data.Length; i += 4)
                        if (data[i + 3] == 0) data[i] = data[i + 1] = data[i + 2] = 0;
                return new Pixels(data, width, height);
            }
            finally
            {
                if (bitmap != IntPtr.Zero) DeleteObject(bitmap);
                Marshal.ReleaseComObject(factory);
            }
        }

        [StructLayout(LayoutKind.Sequential)] private struct SIZE { public int cx, cy; }

        [StructLayout(LayoutKind.Sequential)]
        private struct BITMAP
        {
            public int bmType, bmWidth, bmHeight, bmWidthBytes;
            public ushort bmPlanes, bmBitsPixel;
            public IntPtr bmBits;
        }

        [StructLayout(LayoutKind.Sequential)]
        private struct BITMAPINFOHEADER
        {
            public uint biSize;
            public int biWidth, biHeight;
            public ushort biPlanes, biBitCount;
            public uint biCompression, biSizeImage;
            public int biXPelsPerMeter, biYPelsPerMeter;
            public uint biClrUsed, biClrImportant;
        }

        [ComImport, Guid("bcc18b79-ba16-442f-80c4-8a59c30c463b"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
        private interface IShellItemImageFactory
        {
            [PreserveSig] int GetImage(SIZE size, int flags, out IntPtr bitmap);
        }

        [DllImport("shell32.dll", CharSet = CharSet.Unicode)]
        private static extern int SHCreateItemFromParsingName(string path, IntPtr bindContext, ref Guid id, [MarshalAs(UnmanagedType.Interface)] out IShellItemImageFactory? item);
        [DllImport("gdi32.dll")] private static extern int GetObject(IntPtr handle, int size, out BITMAP info);
        [DllImport("gdi32.dll")] private static extern int GetDIBits(IntPtr dc, IntPtr bitmap, uint start, uint lines, byte[] bits, ref BITMAPINFOHEADER info, uint usage);
        [DllImport("gdi32.dll")] private static extern bool DeleteObject(IntPtr handle);
        [DllImport("user32.dll")] private static extern IntPtr GetDC(IntPtr hwnd);
        [DllImport("user32.dll")] private static extern int ReleaseDC(IntPtr hwnd, IntPtr dc);
    }
}
