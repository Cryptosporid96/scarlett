using Microsoft.UI;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Scarlett.Controls;
using Scarlett.Models;
using Scarlett.Services;
using Scarlett.Theming;
using System;
using System.Collections.Generic;
using System.Linq;

namespace Scarlett.Surfaces
{
    /// <summary>
    /// Settings → System → Lights: the rings around an Ally's sticks, where Scarlett knows how to set them
    /// (AllyLighting), and the X20's Xbox button light. It sits in System rather than Controller: the lights belong to the
    /// device, not to a controller map, and the Controller category is the map editor, whose every page is about one map.
    /// The power button light follows, last of the Lights (SystemSettingsRows).
    /// </summary>
    internal sealed class StickLightingSettingsRows : SettingsRowsBase
    {
        public StickLightingSettingsRows(SettingsRowsContext context) : base(context) { }

        /// <summary>No category of its own: a group of System's, after how Scarlett starts.</summary>
        public override void Register() =>
            AddRows("system.stickLighting", SettingsViewModel.SystemId, 400, StickLightingRows);

        /// <summary>The stick lighting rows show (and with them the Lights heading): the device's lights are ones Scarlett can set.</summary>
        internal static bool HasLights => Services.Devices.Handheld.Current.Lighting?.Supported == true;

        /// <summary>
        /// On, brightness, colour and effect. Every change saves and is written at once; nothing is written before the
        /// first change. Blocked, with who has them, while another app sets the lights. On a controller that is a
        /// Windows Dynamic Lighting device, also the way to the lights and the state of Windows Dynamic Lighting.
        /// </summary>
        private PadRow[] StickLightingRows()
        {
            if (!HasLights) return Array.Empty<PadRow>();
            var d = SettingsStore.Data;
            // What the rows show before the first change: the defaults, which are what the first change starts from.
            StickLighting Shown() => d.StickLighting ?? new StickLighting();
            void Change(Action<StickLighting> change)
            {
                var next = Shown().Copy();
                change(next);
                d.StickLighting = next;
                SettingsStore.Save();
                AllyLighting.Changed();
            }
            string? OffNote() => Shown().On ? null : L10n.Format("UsedWhen0IsOn", L10n.Get("StickLighting"));
            // The exact colour to come back to: the last one the user set, else the colour on screen.
            string LastCustom()
            {
                string? saved = d.LastCustomStickColour;
                if (StickLightingReports.IsCustom(saved)) return saved!;
                string shown = Shown().Colour;
                if (StickLightingReports.IsCustom(shown)) return shown;
                var c = StickLightingReports.ColourOf(shown);
                return StickLightingReports.CustomId(c.R, c.G, c.B);
            }
            var colours = StickLightingReports.Palette;
            var effects = StickLightingReports.Effects;
            var dynamicLighting = new List<PadRow>();
            if (AllyLighting.DynamicLightingDevice)
                // Windows drives these lights unless told not to: set them on the controller (Scarlett turns Dynamic
                // Lighting off for it) or through Windows, which hands them to one app at a time.
                dynamicLighting.Add(new PadRow { Label = L10n.Get("StickLightingWay"), Glyph = "\uE8AB",
                    Detail = L10n.Get("StickLightingWayDescription"),
                    Blocked = StickLightingBlocked,
                    Note = () => L10n.Get(AllyLighting.Mode == StickLightingMode.Windows ? "StickLightingWayWindowsNote" : "StickLightingWayControllerNote"),
                    Options = new[] { L10n.Get("StickLightingWayController"), L10n.Get("StickLightingWayWindows") },
                    Selected = () => AllyLighting.Mode == StickLightingMode.Windows ? 1 : 0,
                    Choose = i =>
                    {
                        d.StickLightingWay = StickLightingLamps.IdOf(i == 1 ? StickLightingMode.Windows : StickLightingMode.Controller);
                        SettingsStore.Save();
                        AllyLighting.ModeChanged();
                        // The Dynamic Lighting row below says something else in each mode.
                        Settings.Rebuild();
                    } });
            switch (AllyLighting.DynamicLightingRow)
            {
                case StickDynamicLightingRow.Holder:
                    // Windows hands these lights to one app at a time: say who has them, and open the page where the
                    // user decides (Scarlett can't take them by itself).
                    dynamicLighting.Add(new PadRow { Label = L10n.Get("StickLightingDynamicLighting"), Glyph = "\uE82F",
                        Detail = L10n.Get("StickLightingDynamicLightingDescription"),
                        Blocked = StickLightingBlocked,
                        Value = () => StickLampsHolderName(AllyLampArray.Holder),
                        Note = () => StickLampsHolderNote(AllyLampArray.Holder),
                        Invoke = () => Host.OpenUri(DynamicLightingSettings) });
                    break;
                case StickDynamicLightingRow.Switch:
                    // On the controller: Windows' switch, which Scarlett turns off for the controller and back on later.
                    dynamicLighting.Add(new PadRow { Label = L10n.Get("StickLightingDynamicLighting"), Glyph = "\uE82F",
                        Detail = L10n.Get("StickLightingSwitchDescription"),
                        Blocked = StickLightingBlocked,
                        Value = () => StickSwitchName(AllyLighting.SwitchShown),
                        Note = () => StickSwitchNote(AllyLighting.SwitchNote),
                        Invoke = () => Host.OpenUri(DynamicLightingSettings) });
                    break;
            }
            var xboxButton = new List<PadRow>();
            if (XboxButtonLight.Supported)
                // The X20's Xbox button has a light of its own, which only stays on while something keeps sending it.
                xboxButton.Add(new PadRow { Label = L10n.Get("XboxButtonLight"), Glyph = "\uE7FC",
                    Detail = L10n.Get("XboxButtonLightDescription"),
                    Blocked = StickLightingBlocked,
                    IsOn = () => XboxButtonLight.On,
                    Adjust = _ =>
                    {
                        d.XboxButtonLight = !XboxButtonLight.On;
                        SettingsStore.Save();
                        XboxButtonLight.Changed();
                    } });
            return
            [
                PadRow.Section(L10n.Get("Lights")),
                new() { Label = L10n.Get("StickLighting"), Glyph = "\uEA80",
                    Detail = L10n.Get("StickLightingDescription"),
                    Blocked = StickLightingBlocked,
                    Note = () => d.StickLighting == null ? L10n.Get("StickLightingNotSetYet")
                        : Services.Devices.Handheld.Current.Lighting?.NoteKey is string note ? L10n.Get(note) : null,
                    IsOn = () => Shown().On,
                    Adjust = _ => Change(lighting => lighting.On = !lighting.On),
                    Preview = () => StickLightingPicture(Shown()) },
                new() { Label = L10n.Get("StickLightingBrightness"), Glyph = "\uE706", Indent = true,
                    Blocked = StickLightingBlocked,
                    // On the controller (Aura), colour cycle and rainbow can only be dimmed by the chip's own level, which
                    // not every Ally honours; through Dynamic Lighting Scarlett dims every effect itself.
                    Note = () => OffNote() ?? (AllyLighting.BrightnessDims(Shown().Effect) ? null : L10n.Get("StickLightingBrightnessByController")),
                    Options = new[] { L10n.Get("StickLightingLow"), L10n.Get("StickLightingMedium"), L10n.Get("StickLightingHigh") },
                    Selected = () => StickLightingReports.Level(Shown()) - 1,
                    Choose = i => Change(lighting => lighting.Brightness = i + 1),
                    Preview = () => StickLightingPicture(Shown()),
                    PreviewOption = i => { var lighting = Shown().Copy(); lighting.Brightness = i + 1; return StickLightingPicture(lighting); } },
                new() { Label = L10n.Get("StickLightingColour"), Glyph = "\uE790", Indent = true,
                    Blocked = StickLightingBlocked,
                    Note = () => OffNote() ?? (StickLightingReports.UsesColour(Shown().Effect) ? null : L10n.Get("StickLightingColourNotUsed")),
                    Options = colours.Select(colour => StickColourName(colour.Id)).Append(L10n.Get("StickColourCustom")).ToArray(),
                    Selected = () => StickLightingReports.ColourIndex(Shown().Colour),
                    // Picking Custom again reopens the sliders, even when it is already the current option.
                    ChooseAgain = i => i == colours.Length,
                    Choose = i =>
                    {
                        if (i != colours.Length) { Change(lighting => lighting.Colour = colours[i].Id); return; }
                        // Reopening Custom restores the last exact colour, not a palette colour turned into an id.
                        string last = LastCustom();
                        Change(lighting =>
                        {
                            lighting.Colour = last;
                            d.LastCustomStickColour = last;
                        });
                        OpenStickColourPage(Change, Shown);
                    },
                    Preview = () => StickLightingPicture(Shown()),
                    PreviewOption = i =>
                    {
                        var lighting = Shown().Copy();
                        lighting.Colour = i == colours.Length ? LastCustom() : colours[i].Id;
                        return StickLightingPicture(lighting);
                    } },
                new() { Label = L10n.Get("StickLightingEffect"), Glyph = "\uE8B1", Indent = true,
                    Blocked = StickLightingBlocked, Note = OffNote,
                    Options = effects.Select(effect => StickEffectName(effect.Id)).ToArray(),
                    Selected = () => StickLightingReports.EffectIndex(Shown().Effect),
                    Choose = i => Change(lighting => lighting.Effect = effects[i].Id),
                    Preview = () => StickLightingPicture(Shown()),
                    PreviewOption = i => { var lighting = Shown().Copy(); lighting.Effect = effects[i].Id; return StickLightingPicture(lighting); } },
                .. dynamicLighting,
                .. xboxButton,
            ];
        }

        /// <summary>
        /// Settings → System → Lights → Colour → Custom: three channel steppers for an exact colour, with the
        /// rings beside them showing it. Picking Custom again reopens this page.
        /// </summary>
        private void OpenStickColourPage(Action<Action<StickLighting>> change, Func<StickLighting> shown)
        {
            var title = L10n.Get("StickColourCustom");
            var detail = L10n.Get("StickColourCustomDescription");
            var p = new PadPanel(PanelSide.Full, title, detail, settingsRows: Settings.Active != null);

            void Set(byte r, byte g, byte b)
            {
                string customId = StickLightingReports.CustomId(r, g, b);
                change(lighting =>
                {
                    lighting.Colour = customId;
                    SettingsStore.Data.LastCustomStickColour = customId;
                });
                Settings.Active?.Refresh();
            }
            void SetChannel(int channel, byte value)
            {
                var colour = StickLightingReports.ColourOf(shown().Colour);
                byte[] rgb = { colour.R, colour.G, colour.B };
                rgb[channel] = value;
                Set(rgb[0], rgb[1], rgb[2]);
            }
            byte Channel(int channel)
            {
                var colour = StickLightingReports.ColourOf(shown().Colour);
                return channel switch { 0 => colour.R, 1 => colour.G, _ => colour.B };
            }
            PadRow ChannelRow(string label, int channel) => new()
            {
                Label = label, Indent = true, Stepper = true,
                Value = () => Channel(channel).ToString(),
                Fraction = () => Channel(channel) / 255.0,
                Adjust = step => SetChannel(channel, (byte)Math.Clamp(Channel(channel) + step * 5, 0, 255)),
                Preview = () => StickLightingPicture(shown()),
            };
            p.List.SetRows(new[]
            {
                new PadRow { Label = title, Glyph = "\uE790",
                    Value = () => { var c = StickLightingReports.ColourOf(shown().Colour); return $"{c.R} · {c.G} · {c.B}"; },
                    Preview = () => StickLightingPicture(shown()) },
                ChannelRow(L10n.Get("StickColourRed"), 0),
                ChannelRow(L10n.Get("StickColourGreen"), 1),
                ChannelRow(L10n.Get("StickColourBlue"), 2),
            });
            Settings.OpenPage(p, title, detail);
        }

        /// <summary>Settings → Personalization → Dynamic Lighting, where Background light control is.</summary>
        private const string DynamicLightingSettings = "ms-settings:personalization-lighting";

        private static string StickLampsHolderName(StickLampsHolder holder) => holder switch
        {
            StickLampsHolder.Scarlett => "Scarlett",
            StickLampsHolder.OtherInBackground => L10n.Get("StickLampsOtherDuringGames"),
            StickLampsHolder.Other => L10n.Get("StickLampsOtherApp"),
            _ => L10n.Get("StickLampsNotAsked"),
        };

        private static string? StickLampsHolderNote(StickLampsHolder holder) => holder switch
        {
            StickLampsHolder.OtherInBackground => L10n.Get("StickLampsOtherDuringGamesNote"),
            StickLampsHolder.Other => L10n.Get("StickLampsOtherAppNote"),
            _ => null,
        };

        /// <summary>Windows' Dynamic Lighting switch for the controller, as the row's value.</summary>
        private static string StickSwitchName(DynamicLightingShown shown) => shown switch
        {
            DynamicLightingShown.OffForController => L10n.Get("StickLightingSwitchOffForController"),
            DynamicLightingShown.Off => L10n.Get("Off"),
            DynamicLightingShown.On => L10n.Get("On"),
            _ => L10n.Get("StickLightingSwitchUnknown"),
        };

        private static string? StickSwitchNote(DynamicLightingNote note) => note switch
        {
            DynamicLightingNote.NotSetYet => L10n.Get("StickLightingSwitchNotSetYet"),
            DynamicLightingNote.ScarlettTurnedOff => L10n.Get("StickLightingSwitchTurnedOff"),
            DynamicLightingNote.StillOn => L10n.Get("StickLightingSwitchStillOn"),
            _ => null,
        };

        /// <summary>Why the lighting rows can't be changed now (another app sets the lights), or null.</summary>
        private static string? StickLightingBlocked()
        {
            if (AllyLighting.HeldBy() is not { } held) return null;
            if (held.InControl) return L10n.Format("StickLightingNeedsControl0", held.Name);
            return L10n.Format("StickLightingAppRunning0", held.Name);
        }

        private static string StickColourName(string id) => id switch
        {
            "red" => L10n.Get("StickColourRed"),
            "orange" => L10n.Get("StickColourOrange"),
            "yellow" => L10n.Get("StickColourYellow"),
            "green" => L10n.Get("StickColourGreen"),
            "cyan" => L10n.Get("StickColourCyan"),
            "blue" => L10n.Get("StickColourBlue"),
            "purple" => L10n.Get("StickColourPurple"),
            "pink" => L10n.Get("StickColourPink"),
            _ => L10n.Get("StickColourWhite"),
        };

        private static string StickEffectName(string id) => id switch
        {
            StickLightingReports.Breathing => L10n.Get("StickEffectBreathing"),
            StickLightingReports.ColourCycle => L10n.Get("StickEffectColourCycle"),
            StickLightingReports.Rainbow => L10n.Get("StickEffectRainbow"),
            _ => L10n.Get("StickEffectStatic"),
        };

        /// <summary>The spectrum the rainbow effect goes round.</summary>
        private static Brush StickGradientBrush()
        {
            var gradient = new LinearGradientBrush { StartPoint = new Windows.Foundation.Point(0, 0), EndPoint = new Windows.Foundation.Point(1, 1) };
            byte[][] stops = { new byte[] { 255, 0, 0 }, new byte[] { 255, 200, 0 }, new byte[] { 0, 255, 0 }, new byte[] { 0, 200, 255 }, new byte[] { 160, 0, 255 } };
            for (int i = 0; i < stops.Length; i++)
                gradient.GradientStops.Add(new GradientStop { Color = ColorHelper.FromArgb(255, stops[i][0], stops[i][1], stops[i][2]), Offset = i / (double)(stops.Length - 1) }); // tokens: local (the lights' rainbow effect)
            return gradient;
        }

        /// <summary>
        /// The two rings as these settings light them: the colour (a rainbow for the effects that pick their own), dimmer
        /// at the lower levels, and a dim outline when off. A sketch, not a promise of the exact shade.
        /// </summary>
        private static UIElement StickLightingPicture(StickLighting lighting)
        {
            // The full colour, dimmed by opacity below: the colour as sent at Low would look nearly black on screen,
            // while the rings themselves look brighter than their power.
            var colour = StickLightingReports.ColourOf(lighting.Colour);
            Brush stroke;
            if (!lighting.On) stroke = new SolidColorBrush(Palette.LightAt(Theming.Opacity.Stronger));
            else if (!StickLightingReports.UsesColour(lighting.Effect)) stroke = StickGradientBrush();
            else stroke = new SolidColorBrush(ColorHelper.FromArgb(255, colour.R, colour.G, colour.B)); // tokens: local (the lights' own colour)
            // Levels 1–3 drawn at increasing strength; the real rings differ less than this at the top.
            double opacity = !lighting.On ? 1 : 0.35 + 0.65 * (StickLightingReports.Level(lighting) - 1) / (StickLightingReports.MaxLevel - 1);
            var rings = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 48, HorizontalAlignment = HorizontalAlignment.Left, Margin = new Thickness(8, 8, 0, 0) };
            for (int i = 0; i < 2; i++)
                rings.Children.Add(new Microsoft.UI.Xaml.Shapes.Ellipse
                {
                    Width = 96, Height = 96, StrokeThickness = 10, Stroke = stroke, Opacity = opacity,
                    Fill = new SolidColorBrush(Palette.Surface),
                });
            return rings;
        }
    }
}
