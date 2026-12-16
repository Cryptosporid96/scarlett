using Scarlett.HostApi;
using Scarlett.Models;
using Scarlett.Services;
using System;
using System.Collections.Generic;
using System.Linq;

namespace Scarlett.Surfaces
{
    /// <summary>
    /// What the game page's Performance strip is shown for, the context of <c>gamepage.performance.tile</c>: the game
    /// (null when the page shows none of the library's, or an app, or the download or the loading screen is in the strip's
    /// way), whether presets are in force on this device (GamePresets.InForceHere), the game's preset (on; saved at all, on
    /// or off), and what this device can set: power (Scarlett controls it), the frame rate limit (the graphics driver has
    /// one), the display mode (its modes can be read), RSR, FSR 4, AFMF, CPU boost and the fan mode.
    /// </summary>
    internal sealed record GamePerformanceState(Game? Game, bool InForce, bool On, bool Saved, bool Power, bool FrameLimit,
        bool Display, bool Rsr, bool Fsr4, bool FrameGen, bool CpuBoost, bool Fan)
    {
        /// <summary>No strip: no game for it.</summary>
        public static readonly GamePerformanceState None = new(null, false, false, false, false, false, false, false, false, false, false, false);

        /// <summary>The strip shows: a game of the library, and presets are in force here.</summary>
        public bool Shown => Game != null && InForce;

        /// <summary>The game has no preset at all: the strip's first tile makes one (a copy of the normal settings).</summary>
        public bool MakesOne => Shown && !Saved;

        /// <summary>The graphics driver has one of the features a preset holds.</summary>
        public bool Graphics => Rsr || Fsr4 || FrameGen;

        /// <summary>CPU boost or the fan mode can be set.</summary>
        public bool FanOrCpu => CpuBoost || Fan;
    }

    /// <summary>
    /// gamepage.performance.tile: a tile of the game page's Performance strip: its view (a XAML element in the app,
    /// anything in the tests), what A on it does, and what X does (switch the way of a power tile; null: nothing).
    /// </summary>
    internal sealed record GamePerformanceTile<TView>(TView View, Action Press, Action? Way = null);

    /// <summary>
    /// The game page's Performance strip as a list of tiles, free of XAML: the built-in tiles registered on
    /// <c>gamepage.performance.tile</c> a hundred apart, so a plugin's can go between two, each shown by its rule below
    /// for <see cref="GamePerformanceState"/>; the editor's row each opens at; and which switch their way with X. The
    /// tiles' looks and values are the view's (GamePageSurface.Performance); the cursor along the strip is
    /// <see cref="GamePageViewModel"/>'s. Linked into the tests.
    /// </summary>
    internal static class GamePerformanceStrip
    {
        /// <summary>The contribution point the strip's tiles are registered on.</summary>
        public const string PointId = "gamepage.performance.tile";

        /// <summary>
        /// The built-in tiles, left to right: Game preset (on or off, or Make one), the power on battery and plugged in,
        /// the frame rate limit, the display mode, the graphics driver's features, and the fan mode with CPU boost.
        /// </summary>
        public const string Preset = "preset", Battery = "battery", Plugged = "plugged", FrameLimit = "frameLimit", Display = "display",
            Graphics = "graphics", FanCpu = "fanCpu";

        /// <summary>
        /// Registers the built-in tiles on <paramref name="point"/>, a hundred apart from 100, each shown when its rule
        /// says so (<see cref="Shows"/>).
        /// </summary>
        public static void AddBuiltInTiles<TView>(ContributionRegistry registry, ContributionPoint<GamePerformanceTile<TView>, GamePerformanceState> point,
            GamePerformanceTile<TView> preset, GamePerformanceTile<TView> battery, GamePerformanceTile<TView> plugged,
            GamePerformanceTile<TView> frameLimit, GamePerformanceTile<TView> display, GamePerformanceTile<TView> graphics,
            GamePerformanceTile<TView> fanCpu)
        {
            var tiles = new[] { (Preset, preset), (Battery, battery), (Plugged, plugged), (FrameLimit, frameLimit), (Display, display), (Graphics, graphics), (FanCpu, fanCpu) };
            for (int i = 0; i < tiles.Length; i++)
            {
                var (id, tile) = tiles[i];
                registry.Add(point, id, tile, (i + 1) * 100, state => Shows(id, state));
            }
        }

        /// <summary>
        /// A built-in tile shows: none without the strip; Game preset always with it; each other tile only where this
        /// device can set what it shows (a PC without power control: the display mode, and the frame rate limit where
        /// the driver has one).
        /// </summary>
        public static bool Shows(string id, GamePerformanceState state) => state.Shown && id switch
        {
            Preset => true,
            Battery or Plugged => state.Power,
            FrameLimit => state.FrameLimit,
            Display => state.Display,
            Graphics => state.Graphics,
            FanCpu => state.FanOrCpu,
            _ => false,
        };

        /// <summary>The tiles that show for <paramref name="state"/>, in the registry's order, with what A on each does: what the page's model is given.</summary>
        public static IReadOnlyList<(string Id, Action Press)> Tiles<TView>(ContributionRegistry registry,
            ContributionPoint<GamePerformanceTile<TView>, GamePerformanceState> point, GamePerformanceState state) =>
            state.Shown ? registry.Visible(point, state).Select(c => (c.Id, c.Value.Press)).ToArray() : Array.Empty<(string, Action)>();

        /// <summary>
        /// The Game preset editor's row a built-in tile opens it at (A): the switch, a power row, the frame rate limit,
        /// the display's first row, the first of the graphics rows this device has, CPU boost or else the fan mode.
        /// Null for a tile that isn't built in.
        /// </summary>
        public static PresetRow? RowOf(string id, GamePerformanceState state) => id switch
        {
            Preset => PresetRow.Switch,
            Battery => PresetRow.Battery,
            Plugged => PresetRow.Plugged,
            FrameLimit => PresetRow.FrameLimit,
            Display => PresetRow.Resolution,
            Graphics => state.Rsr ? PresetRow.Rsr : state.Fsr4 ? PresetRow.Fsr4 : PresetRow.FrameGen,
            FanCpu => state.CpuBoost ? PresetRow.CpuBoost : PresetRow.FanMode,
            _ => null,
        };

        /// <summary>X switches the tile's way (Manual, Dynamic, Battery life), as on the editor's power rows.</summary>
        public static bool IsPower(string id) => id is Battery or Plugged;
    }
}
