using Microsoft.UI;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Scarlett.Layout;
using Scarlett.Layout.Rendering;
using Scarlett.Services;
using Scarlett.Surfaces;
using Scarlett.Theming;
using System;
using System.Collections.Generic;

namespace Scarlett.Pages
{
    // The one cursor (docs/layout-renderer.md, section 7). The focus manager holds the frame's regions (the header's
    // buttons, from shell.json) and the showing tab's (Home's and the Library's from their layouts, the other tabs' from
    // ScreenRegions), and answers where a move goes. Here the shell puts the cursor where it answers, with the ring, the
    // footer and the sound, and handles the presses on the header and the Library's rail. Inside a tab's own regions the tab handles
    // the presses and asks for a move (IShellHost.Leave) when it can't use one.
    // LB/RB still switch tabs; the tab names themselves are never focused.
    public sealed partial class ShellPage
    {
        private FocusManager _focus = null!;

        /// <summary>The frame's regions' elements by region ID (the header's buttons and the content).</summary>
        private readonly Dictionary<string, FrameworkElement> _frameParts = new(StringComparer.Ordinal);

        /// <summary>The header's buttons in their order, for <see cref="KeepHeaderPlace"/>.</summary>
        private Border[] HeaderButtons => new[] { DownloadIndicator, HeaderSettings, HeaderPower };

        private static SolidColorBrush RingBrush => Palette.FocusRingBrush;
        private static readonly SolidColorBrush NoRing = new(Colors.Transparent);

        /// <summary>
        /// Makes the cursor: the frame's regions are the arranged layout's (or the last resort's), each showing while its
        /// element is visible. Called as soon as the frame is arranged, and again when a development theme draws it from
        /// another layout, which keeps the cursor (<see cref="FocusManager.Reframe"/>).
        /// </summary>
        private void MakeFocus(LayoutPlan? framePlan)
        {
            var plan = framePlan ?? ShellLayout.LastResort();
            _frameParts.Clear();
            foreach (var region in plan.Regions)
                if (region.Id != null && region.Name != null && _shellParts.TryGetValue(region.Name, out var element)) _frameParts[region.Id] = element;
            // Where a region is on screen is asked only for a spatial move, which only a frame that says "spatial" makes.
            var frame = FocusGraph.FromPlan(plan, showing: id => !_frameParts.TryGetValue(id, out var element) || element.Visibility == Visibility.Visible,
                bounds: id => _frameParts.TryGetValue(id, out var element) ? LayoutBounds.Of(element) : null);
            if (_focus == null) _focus = new FocusManager(frame);
            else _focus.Reframe(frame);
        }

        /// <summary>A tab's regions: its own when it has more than its content, otherwise the one region every plain tab has.</summary>
        private static FocusGraph FocusOf(ISurface tab) => tab is IFocusSurface focus ? focus.Focus : ScreenRegions.Plain;

        /// <summary>
        /// The cursor is on the showing tab's content as the shell has always counted it: where the tab starts, or its
        /// search bar (which then has the cursor, typing or not).
        /// </summary>
        private bool InContent
        {
            get
            {
                var at = _focus.Cursor;
                if (at.InFrame) return false;
                return at.Region == _focus.Screen?.Start || (at.Region == ScreenRegions.Search && ShowingTab is ISearchable);
            }
        }

        /// <summary>
        /// Puts the cursor on <paramref name="spot"/>: the rings are drawn again, Home hears where it went (its hero
        /// follows Quick Resume's cards while the cursor is on them, and the row's pick once it is back on the row), the
        /// footer follows and the move sounds. Onto a search bar Home isn't told, as it never was.
        /// </summary>
        /// <param name="sound">False for a cursor put back after a rebuild, which isn't a move the player made.</param>
        private void CursorTo(FocusSpot spot, bool sound = true)
        {
            _focus.Put(spot);
            RefreshFocusVisuals();
            bool search = !spot.InFrame && spot.Region == ScreenRegions.Search && ShowingTab is ISearchable;
            if (!search)
            {
                bool toStrip = !spot.InFrame && ShowingTab == _homeSurface && _homeSurface.IsQuickResume(spot.Region);
                bool toContent = !spot.InFrame && spot.Region == _focus.Screen?.Start;
                _homeSurface.CursorMoved(toStrip, toContent);
            }
            UpdateFooter();
            if (sound) UiSound.Play(ElementSoundKind.Focus);
        }

        /// <summary>The region the cursor is on can't use the press: the cursor goes where the named moves say, or stays.</summary>
        private void Leave(PadButton b)
        {
            if (FocusManager.MoveOf(b) is string move && _focus.Find(move) is { } to) CursorTo(to);
        }

        private void RefreshFocusVisuals()
        {
            RefreshFrameRings();
            foreach (var tab in _tabs) tab.Value.Surface.RefreshFocus();
        }

        /// <summary>
        /// The rings after a tab switch: the header's, the tab going out (it is still fading) and the one coming in. A tab
        /// hidden before the switch and after it is left as it is: nobody sees its rings, and showing it again comes
        /// through here with it as <paramref name="to"/>, which draws them for where the cursor is then. Every other
        /// change of the cursor still refreshes every tab.
        /// </summary>
        private void RefreshFocusVisuals(ISurface from, ISurface to)
        {
            if (from == to) { RefreshFocusVisuals(); return; }
            RefreshFrameRings();
            foreach (var tab in _tabs)
                if (tab.Value.Surface == from || tab.Value.Surface == to) tab.Value.Surface.RefreshFocus();
        }

        private void RefreshFrameRings()
        {
            var at = _focus.Cursor;
            foreach (var (id, element) in _frameParts)
                if (element is Border button) button.BorderBrush = at.InFrame && at.Region == id ? RingBrush : NoRing;
        }

        /// <summary>
        /// A press of A, X, Y or ≡ with the cursor on a region the showing tab's theme layout draws itself (a button, a
        /// list, a carousel from its tile) that binds an action to it: the action runs on the tab's model, before ≡ would
        /// open Options. Under Scarlett Default no tab hands over a drawing (<see cref="ILayoutSurface"/>), so this is one
        /// type check per press. Returns true if used.
        /// </summary>
        private bool LayoutRegionInput(PadButton b)
        {
            if (b is not (PadButton.A or PadButton.X or PadButton.Y or PadButton.Menu)) return false;
            if (ShowingTab is not ILayoutSurface { Drawn: { } drawn }) return false;
            var at = _focus.Cursor;
            return !at.InFrame && drawn.Press(at.Region, b);
        }

        /// <summary>Handles input while the cursor is on the header or the Library's rail. Returns true if used.</summary>
        private bool FrameInput(PadButton b)
        {
            var at = _focus.Cursor;
            if (at.InFrame)
            {
                if (b == PadButton.A)
                {
                    // The header's button opens what it stands for; the cursor goes back to where the tab starts first.
                    var target = _frameParts.GetValueOrDefault(at.Region);
                    if (_focus.Start is { } start) CursorTo(start);
                    if (target == DownloadIndicator) ShowDownloads();
                    else if (target == HeaderSettings) OpenSettings();
                    else OpenHomeMenu(MenuTab.System); // the header's power button
                }
                else Leave(b);
                return true;
            }
            if (at.Region != ScreenRegions.Rail) return false;
            // Only a screen with a rail (the Library) has one: switching tabs puts the cursor back in the content.
            if (ShowingTab is not IRailSurface rail) return false;
            int index = rail.RailIndex;
            switch (b)
            {
                case PadButton.Up when index > 0: SelectRail(rail, index - 1); break;
                case PadButton.Down when index < rail.RailCount - 1: SelectRail(rail, index + 1); break;
                // A goes into the section as Right does.
                case PadButton.A: Leave(PadButton.Right); break;
                case PadButton.B: Leave(PadButton.B); ShowTab(_homeSurface); break;
                default: Leave(b); break;
            }
            return true;
        }

        private void SelectRail(IRailSurface rail, int index)
        {
            rail.SelectRail(index);
            RefreshFocusVisuals();
            UiSound.Play(ElementSoundKind.Focus);
        }

        /// <summary>
        /// The downloads button came or went with the cursor on the header. The cursor stays at the same place along the
        /// header's buttons, so it is now on the button next to the one it was on (or the last); as before, the rings
        /// aren't drawn again until the next move. This keeps what the header did when it counted its buttons by place.
        /// </summary>
        private void KeepHeaderPlace(bool downloadsWasShowing)
        {
            var at = _focus.Cursor;
            if (!at.InFrame) return;
            var buttons = HeaderButtons;
            int place = 0, count = 0;
            for (int i = 0; i < buttons.Length; i++)
            {
                bool shown = buttons[i] == DownloadIndicator ? downloadsWasShowing : buttons[i].Visibility == Visibility.Visible;
                if (!shown) continue;
                if (_frameParts.GetValueOrDefault(at.Region) == buttons[i]) place = count;
                count++;
            }
            int seen = 0;
            Border? last = null;
            foreach (var button in buttons)
            {
                if (button.Visibility != Visibility.Visible) continue;
                last = button;
                if (seen++ == place) break;
            }
            foreach (var (id, element) in _frameParts)
                if (element == last) { _focus.Put(new FocusSpot(true, id)); return; }
        }
    }
}
