using Scarlett.Services;
using System.Text.Json.Nodes;
using static Scarlett.Surfaces.GameMenuState;

namespace Scarlett.Surfaces
{
    internal sealed partial class GameMenuSurface
    {
        /// <summary>
        /// What the Frame rate limit tile and row add while the running game presents over the limit (FrameLimitCheck):
        /// AMD's limit only acts in exclusive full screen. Only over a game, with a limit on; null otherwise.
        /// </summary>
        private string? MenuFrameLimitNote(JsonObject? st) =>
            !_menuHome && st != null && MenuFrameLimitNow(st) > 0 && Bool(Obj(st, "gfx"), "frtcNl") == true ? L10n.Get("FrameLimitNotLimiting") : null;
    }
}
