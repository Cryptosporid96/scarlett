using Microsoft.UI.Dispatching;
using Scarlett.Controls;
using Scarlett.HostApi;
using Scarlett.Models;
using Scarlett.Services;
using Scarlett.Theming;
using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using Windows.UI;

namespace Scarlett.Surfaces
{
    // ≡ Options used to make its panel anew on every press: a dozen rows of text, glyphs and values, made and laid out in
    // the press, well past a frame on the Ally. Now the panel last built is kept and shown again while its rows would come
    // out the same (the same kinds of rows, with the same parts: PadList.TryReuseRows), with the words and values of the
    // game it is opened for now; and a first one is built ahead, out of the tree, while Scarlett is idle after start (the
    // shell's warm-up), so even the first press after start only fills it in.
    internal sealed partial class GameOptionsPanels : IWarmSurface
    {
        private readonly DispatcherQueue? _dispatcher;

        // The panel last built, with the look it was drawn with and the count of look changes then. Shown again only once
        // it is out of the tree (a closed panel leaves it a moment after its slide out) and not open.
        private PadPanel? _optionsPanel;
        private string _optionsLook = "";
        private int _optionsKeptEpoch;
        // Counts the look's changes (accent, pad faces), which can come from any thread.
        private int _optionsEpoch;
        private bool _optionsWarming;

        // The steps of the build ahead are this far apart at least, each at the dispatcher's low priority.
        private const int OptionsWarmGapMs = 20;

        /// <summary>What ≡ Options' panel is drawn with now, as text: a kept panel drawn with something else is built again.</summary>
        private static string OptionsLook()
        {
            static uint Argb(Color c) => (uint)c.A << 24 | (uint)c.R << 16 | (uint)c.G << 8 | c.B;
            var key = new StringBuilder();
            key.Append(Argb(Palette.Surface)).Append(',').Append(Argb(Palette.FocusFill)).Append(',').Append(Argb(Palette.OverlayLight))
                .Append(',').Append(Argb(Palette.Accent))
                .Append('|').Append(TypeRamp.TitleLarge).Append(',').Append(TypeRamp.Subtitle).Append(',').Append(TypeRamp.BodyLarge)
                .Append(',').Append(TypeRamp.BodySmall).Append(',').Append(TypeRamp.Label).Append(',').Append(TypeRamp.TitleSmall)
                .Append(',').Append(TypeRamp.Caption).Append(',').Append(Metrics.List.RowHeight.ToString(CultureInfo.InvariantCulture))
                .Append(',').Append(Metrics.List.HeaderHeight.ToString(CultureInfo.InvariantCulture)).Append(',').Append(Shape.CornerMedium.TopLeft)
                .Append(',').Append(Motion.Normal.Ticks).Append(',').Append(Motion.Fast.Ticks).Append('|').Append(PadFace.PlayStation);
            return key.ToString();
        }

        /// <summary>Keeps <paramref name="p"/> as ≡ Options' panel, unless the look changed while it was built.</summary>
        private void KeepOptionsPanel(PadPanel p, int epoch)
        {
            if (epoch != Volatile.Read(ref _optionsEpoch)) return;
            _optionsPanel = p;
            _optionsLook = OptionsLook();
            _optionsKeptEpoch = epoch;
        }

        /// <summary>
        /// The panel kept, with <paramref name="rows"/> and <paramref name="title"/> in it, when it is closed and out of the
        /// tree, drawn as it would be now, and its rows have the same parts; otherwise null (a new one is due).
        /// </summary>
        private PadPanel? ReusableOptionsPanel(List<PadRow> rows, string title)
        {
            if (_optionsPanel is not { } p || p.Parent != null || _host.IsPanelOpen(p)
                || _optionsKeptEpoch != Volatile.Read(ref _optionsEpoch) || _optionsLook != OptionsLook()) return null;
            if (!p.List.TryReuseRows(rows)) return null;
            p.Title = title;
            return p;
        }

        /// <summary>The accent or the pad's faces changed (any thread): the panel kept is drawn again, ahead, once Scarlett is idle.</summary>
        private void OptionsLookChanged()
        {
            Interlocked.Increment(ref _optionsEpoch);
            _dispatcher?.TryEnqueue(DispatcherQueuePriority.Low, () => _host.WarmSoon(this));
        }

        /// <summary>
        /// The shell's warm-up, while Scarlett is in front and left alone: ≡ Options' panel built ahead for what it would be
        /// opened for now, unless one is kept that is drawn as it would be now. In two steps a few frames apart: the rows,
        /// then the panel. Not while a plugin adds rows to it (its code runs only when you open it), nor for a game whose
        /// rows would ask a store for something.
        /// </summary>
        public void Warm()
        {
            if (_optionsWarming) return;
            if (_optionsPanel is { } kept && (kept.Parent != null || _host.IsPanelOpen(kept))) return; // in use: kept as it is
            if (_optionsPanel != null && _optionsKeptEpoch == Volatile.Read(ref _optionsEpoch) && _optionsLook == OptionsLook()) return;
            if (_contributions.All(ShellContributions.GameActions).Any(c => c.Owner != ContributionRegistry.ScarlettOwner)) return;
            if (_dispatcher == null) return;
            _optionsWarming = true;
            int epoch = Volatile.Read(ref _optionsEpoch);
            long at = FrameProbe.Stamp();
            List<PadRow>? found = null;
            string title = "";
            try
            {
                // Not for an Epic or Xbox game: its achievements row asks the store for them when they aren't fresh, and
                // nothing is asked of the network here (that game's panel is built as it opens, as before).
                if (OptionsTarget() is { } target && target.Target.Game is not { Source: GameSource.Epic or GameSource.Xbox })
                {
                    found = OptionsRows(target.Target);
                    title = target.Title;
                }
            }
            catch (Exception ex) { DebugLogger.Log($"[Options] building ahead failed: {ex.Message}"); }
            FrameProbe.AddWorkSince("panel:options:warm", at);
            FrameProbe.AddWorkSince("panel:options:warm:rows", at);
            if (found == null)
            {
                _optionsWarming = false;
                return;
            }
            List<PadRow> rows = found;
            var dispatcher = _dispatcher;
            _ = Task.Delay(OptionsWarmGapMs).ContinueWith(_ =>
            {
                if (!dispatcher.TryEnqueue(DispatcherQueuePriority.Low, BuildAhead)) dispatcher.TryEnqueue(() => _optionsWarming = false);
            }, TaskScheduler.Default);

            void BuildAhead()
            {
                long step = FrameProbe.Stamp();
                try
                {
                    // Opened meanwhile, or its look changed: left to the opening, or to the next warm-up.
                    if (epoch == Volatile.Read(ref _optionsEpoch) && (_optionsPanel is not { } now || (now.Parent == null && !_host.IsPanelOpen(now))))
                    {
                        NewOptionsPanel(rows, title);
                        DebugLogger.Log($"[Options] panel built ahead ({rows.Count} rows)");
                    }
                }
                catch (Exception ex) { DebugLogger.Log($"[Options] building ahead failed: {ex.Message}"); }
                finally { _optionsWarming = false; }
                FrameProbe.AddWorkSince("panel:options:warm", step);
                FrameProbe.AddWorkSince("panel:options:warm:panel", step);
            }
        }
    }
}
