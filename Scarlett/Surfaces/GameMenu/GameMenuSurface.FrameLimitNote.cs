using Scarlett.Services;
using Scarlett.Services.FrameLimiter;
using System.Text.Json.Nodes;
using static Scarlett.Surfaces.GameMenuState;

namespace Scarlett.Surfaces
{
    internal sealed partial class GameMenuSurface
    {
        /// <summary>
        /// What the Frame rate limit tile and row add as a second line, only over a game with a limit on (null otherwise):
        /// why Scarlett's own frame limiter can't be in the game (Smart App Control, anti-cheat, anything else), else
        /// "Not limiting this game" while the game presents over the limit in force (FrameLimitCheck): AMD's limit only
        /// acts in exclusive full screen. The order is FrameLimitLines'.
        /// </summary>
        private string? MenuFrameLimitNote(JsonObject? st)
        {
            if (st == null) return null;
            var gfx = Obj(st, "gfx");
            return FrameLimitLines.Line(!_menuHome, MenuFrameLimitNow(st), Str(gfx, "frtcLim"), Bool(gfx, "frtcNl") == true) switch
            {
                FrameLimitLine.SmartAppControl => L10n.Get("FrameLimitSmartAppControl"),
                FrameLimitLine.AntiCheat => L10n.Get("FrameLimitCantAntiCheat"),
                FrameLimitLine.CantLimit => L10n.Get("FrameLimitCant"),
                FrameLimitLine.NotLimiting => L10n.Get("FrameLimitNotLimiting"),
                _ => null,
            };
        }
    }
}
