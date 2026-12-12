using Scarlett.Models;
using System;

namespace Scarlett.Services
{
    internal static partial class InterfaceScale
    {
        /// <summary>
        /// Whether a window <paramref name="hwnd"/> fits the design to its display: always on a living-room PC, and on
        /// a handheld while the window is on an external display. When that can't be told, a handheld follows Windows.
        /// </summary>
        internal static bool Fits(IntPtr hwnd) => DeviceProfile.IsLivingRoom || BuiltInDisplay.IsExternal(hwnd);
    }
}
