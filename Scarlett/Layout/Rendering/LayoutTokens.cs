using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Media;
using Scarlett.Services;
using Scarlett.Theming;
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using Windows.UI;
using Windows.UI.Text;

namespace Scarlett.Layout.Rendering
{
    /// <summary>
    /// The current value of each token a layout can name, read from <see cref="Palette"/>, <see cref="TypeRamp"/>,
    /// <see cref="Shape"/>, <see cref="Motion"/>, <see cref="Effects"/> and <see cref="Metrics"/> when a generic node is
    /// built. The accent family and the highlight are handed out as the shared brushes that follow the player's choice
    /// (and an applied theme's), so a node drawn with them changes with them.
    /// </summary>
    internal static class LayoutTokens
    {
        /// <summary>A number from the plan: a literal, or a size, radius, measure or duration (in milliseconds) token.</summary>
        public static double? Number(PlanValue value) => value.Kind switch
        {
            PlanValueKind.Number => value.Number,
            PlanValueKind.Token => NumberToken(value.Text!),
            _ => null,
        };

        /// <summary>A color from the plan: a literal or a color token.</summary>
        public static Color? Color(PlanValue value) => value.Kind switch
        {
            PlanValueKind.Color => Palette.Argb(value.Argb),
            PlanValueKind.Token => ColorToken(value.Text!),
            _ => null,
        };

        /// <summary>A brush for a color from the plan: the shared, following brush for the accent family and the highlight, a new one otherwise.</summary>
        public static Brush? Brush(PlanValue value)
        {
            if (value.Kind == PlanValueKind.Token)
                switch (value.Text)
                {
                    case "accent": return Palette.AccentBrush;
                    case "accentMuted": return Palette.AccentMutedBrush;
                    case "accentDim": return Palette.AccentDimBrush;
                    case "focusRing": return Palette.FocusRingBrush;
                }
            return Color(value) is Color color ? new SolidColorBrush(color) : null;
        }

        /// <summary>A type weight by the word a layout writes.</summary>
        public static FontWeight? Weight(PlanValue value) => value.Text switch
        {
            "regular" => TypeRamp.Regular,
            "medium" => TypeRamp.Medium,
            "semiBold" => TypeRamp.SemiBold,
            "bold" => TypeRamp.Bold,
            "display" => TypeRamp.DisplayWeight,
            _ => null,
        };

        /// <summary>A color token's value in use, or null for a name that isn't a color token.</summary>
        public static Color? ColorToken(string name) => ColorTokens.TryGetValue(name, out var token) ? token.Get() : null;

        /// <summary>
        /// A number token's value in use: a type size, radius or measure in pixels (a speed per second, the motion scale
        /// as it is), or a duration in milliseconds as motion plays it (scaled like every other motion); null for a name
        /// that isn't a number token.
        /// </summary>
        public static double? NumberToken(string name)
        {
            if (!NumberTokens.TryGetValue(name, out var token)) return null;
            return LayoutCatalog.Tokens.TryGetValue(name, out var kind) && kind == TokenKind.Duration
                ? Motion.Scaled(token.Get()).TotalMilliseconds
                : token.Get();
        }

        /// <summary>
        /// Gives a color token a theme's value; false, and nothing written, when it already has it or the name isn't a
        /// color token. Before the shell is built only (<see cref="PackageTokens.ApplyAtStart"/>).
        /// </summary>
        internal static bool SetColor(string name, Color value)
        {
            if (!ColorTokens.TryGetValue(name, out var token) || token.Get().Equals(value)) return false;
            token.Set(value);
            return true;
        }

        /// <summary>
        /// Gives a number token a theme's value (a duration in milliseconds before scaling); false, and nothing written,
        /// when it already has it or the name isn't a number token. Before the shell is built only.
        /// </summary>
        internal static bool SetNumber(string name, double value) => Numbers.Set(name, value);

        /// <summary>Whether a token's value in use differs from <paramref name="argb"/> (a color) or <paramref name="number"/>.</summary>
        internal static bool Differs(string name, uint argb) => ColorTokens.TryGetValue(name, out var token) && !token.Get().Equals(Palette.Argb(argb));

        internal static bool Differs(string name, double number) => NumberTokens.TryGetValue(name, out var token) && token.Get() != number;

        // Every token by its name (LayoutCatalog.Tokens), with where its value is kept: the static properties the
        // launcher's code and XAML read (Palette, TypeRamp, Shape, Motion, Effects, Metrics). A token's value is read
        // here when a generic node is built, and written here once at start-up from the applied theme, before anything
        // is drawn. The tests hold this table to the catalog and Scarlett Default's theme.json to the values these
        // properties start with. Durations are kept in milliseconds and speeds per second, before Motion.Scale.
        private static readonly Dictionary<string, (Func<Color> Get, Action<Color> Set)> ColorTokens = new(StringComparer.Ordinal)
        {
            ["background"] = (() => Palette.Background, v => Palette.Background = v),
            ["backgroundPlain"] = (() => Palette.BackgroundPlain, v => Palette.BackgroundPlain = v),
            ["artWash"] = (() => Palette.ArtWash, v => Palette.ArtWash = v),
            ["surfaceSunken"] = (() => Palette.SurfaceSunken, v => Palette.SurfaceSunken = v),
            ["surface"] = (() => Palette.Surface, v => Palette.Surface = v),
            ["surfaceRaised"] = (() => Palette.SurfaceRaised, v => Palette.SurfaceRaised = v),
            ["surfaceFocused"] = (() => Palette.SurfaceFocused, v => Palette.SurfaceFocused = v),
            ["artPlaceholder"] = (() => Palette.ArtPlaceholder, v => Palette.ArtPlaceholder = v),
            ["gameBarChrome"] = (() => Palette.GameBarChrome, v => Palette.GameBarChrome = v),
            ["divider"] = (() => Palette.Divider, v => Palette.Divider = v),
            ["border"] = (() => Palette.Border, v => Palette.Border = v),
            ["text"] = (() => Palette.Text, v => Palette.Text = v),
            ["textStrong"] = (() => Palette.TextStrong, v => Palette.TextStrong = v),
            ["textBody"] = (() => Palette.TextBody, v => Palette.TextBody = v),
            ["textSecondary"] = (() => Palette.TextSecondary, v => Palette.TextSecondary = v),
            ["textTertiary"] = (() => Palette.TextTertiary, v => Palette.TextTertiary = v),
            ["textDim"] = (() => Palette.TextDim, v => Palette.TextDim = v),
            ["textOnLight"] = (() => Palette.TextOnLight, v => Palette.TextOnLight = v),
            ["textOnAccent"] = (() => Palette.TextOnAccent, v => Palette.TextOnAccent = v),
            ["overlayLight"] = (() => Palette.OverlayLight, v => Palette.OverlayLight = v),
            ["shade"] = (() => Palette.Shade, v => Palette.Shade = v),
            ["black"] = (() => Palette.Black, v => Palette.Black = v),
            ["focusRing"] = (() => Palette.FocusRing, v => Palette.FocusRing = v),
            ["focusFill"] = (() => Palette.FocusFill, v => Palette.FocusFill = v),
            ["accent"] = (() => Palette.Accent, v => Palette.Accent = v),
            ["accentMuted"] = (() => Palette.AccentMuted, v => Palette.AccentMuted = v),
            ["accentDim"] = (() => Palette.AccentDim, v => Palette.AccentDim = v),
            ["xboxGreen"] = (() => Palette.XboxGreen, v => Palette.XboxGreen = v),
            ["buttonPrimary"] = (() => Palette.ButtonPrimary, v => Palette.ButtonPrimary = v),
            ["selection"] = (() => Palette.Selection, v => Palette.Selection = v),
            ["danger"] = (() => Palette.Danger, v => Palette.Danger = v),
            ["dangerText"] = (() => Palette.DangerText, v => Palette.DangerText = v),
            ["warning"] = (() => Palette.Warning, v => Palette.Warning = v),
            ["callout"] = (() => Palette.Callout, v => Palette.Callout = v),
        };

        private static readonly Dictionary<string, (Func<double> Get, Action<double> Set)> NumberTokens = new(StringComparer.Ordinal)
        {
            ["caption"] = (() => TypeRamp.Caption, v => TypeRamp.Caption = v),
            ["label"] = (() => TypeRamp.Label, v => TypeRamp.Label = v),
            ["bodySmall"] = (() => TypeRamp.BodySmall, v => TypeRamp.BodySmall = v),
            ["body"] = (() => TypeRamp.Body, v => TypeRamp.Body = v),
            ["bodyLarge"] = (() => TypeRamp.BodyLarge, v => TypeRamp.BodyLarge = v),
            ["subtitle"] = (() => TypeRamp.Subtitle, v => TypeRamp.Subtitle = v),
            ["titleSmall"] = (() => TypeRamp.TitleSmall, v => TypeRamp.TitleSmall = v),
            ["title"] = (() => TypeRamp.Title, v => TypeRamp.Title = v),
            ["titleLarge"] = (() => TypeRamp.TitleLarge, v => TypeRamp.TitleLarge = v),
            ["headline"] = (() => TypeRamp.Headline, v => TypeRamp.Headline = v),
            ["spotlight"] = (() => TypeRamp.Spotlight, v => TypeRamp.Spotlight = v),
            ["display"] = (() => TypeRamp.Display, v => TypeRamp.Display = v),
            ["hero"] = (() => TypeRamp.Hero, v => TypeRamp.Hero = v),
            ["heroLarge"] = (() => TypeRamp.HeroLarge, v => TypeRamp.HeroLarge = v),
            ["radiusSmall"] = (() => Shape.RadiusSmall, v => Shape.RadiusSmall = v),
            ["radiusMedium"] = (() => Shape.RadiusMedium, v => Shape.RadiusMedium = v),
            ["radiusLarge"] = (() => Shape.RadiusLarge, v => Shape.RadiusLarge = v),
            ["radiusXL"] = (() => Shape.RadiusXL, v => Shape.RadiusXL = v),
            ["radiusXXL"] = (() => Shape.RadiusXXL, v => Shape.RadiusXXL = v),
            ["focusRingRadius"] = (() => Shape.FocusRingRadius, v => Shape.FocusRingRadius = v),
            ["durationQuick"] = (() => Motion.QuickMs, v => Motion.QuickMs = v),
            ["durationFast"] = (() => Motion.FastMs, v => Motion.FastMs = v),
            ["durationNormal"] = (() => Motion.NormalMs, v => Motion.NormalMs = v),
            ["durationSlow"] = (() => Motion.SlowMs, v => Motion.SlowMs = v),
            ["focusRingWidth"] = (() => Shape.FocusRingWidth, v => Shape.FocusRingWidth = v),
            ["focusRingWidthLarge"] = (() => Shape.FocusRingWidthLarge, v => Shape.FocusRingWidthLarge = v),
            ["ringGap"] = (() => Shape.RingGap, v => Shape.RingGap = v),
            ["overlineSpacing"] = (() => TypeRamp.OverlineSpacing, v => TypeRamp.OverlineSpacing = (int)Math.Round(v)),
            ["tileSpeed"] = (() => Motion.TileRate, v => Motion.TileRate = v),
            ["ringSpeed"] = (() => Motion.RingRate, v => Motion.RingRate = v),
            ["scrollSpeed"] = (() => Motion.ScrollRate, v => Motion.ScrollRate = v),
            ["marqueeDelay"] = (() => Motion.MarqueeDelayMs, v => Motion.MarqueeDelayMs = v),
            ["marqueeHold"] = (() => Motion.MarqueeHoldMs, v => Motion.MarqueeHoldMs = v),
            ["marqueeSpeed"] = (() => Motion.MarqueeRate, v => Motion.MarqueeRate = v),
            ["motionScale"] = (() => Motion.ThemeScale, v => Motion.ThemeScale = v),
            ["menuBlur"] = (() => Effects.MenuBlurRadius, v => Effects.MenuBlurRadius = (int)Math.Round(v)),
            ["menuBlurRecorded"] = (() => Effects.MenuRecordedBlurRadius, v => Effects.MenuRecordedBlurRadius = (int)Math.Round(v)),
            ["heroFrost"] = (() => Effects.HeroFrost, v => Effects.HeroFrost = v),
            ["cardGlowResting"] = (() => Effects.CardGlowResting, v => Effects.CardGlowResting = v),
            ["cardGlowFocused"] = (() => Effects.CardGlowFocused, v => Effects.CardGlowFocused = v),
            ["homeRow.glow"] = (() => Effects.HomeRowGlow, v => Effects.HomeRowGlow = v),
            ["homeRow.focusHeight"] = (() => Metrics.HomeRow.FocusHeight, v => Metrics.HomeRow.FocusHeight = v),
            ["homeRow.wideTileHeight"] = (() => Metrics.HomeRow.WideTileHeight, v => Metrics.HomeRow.WideTileHeight = v),
            ["homeRow.tileSquare"] = (() => Metrics.HomeRow.TileSquare, v => Metrics.HomeRow.TileSquare = v),
            ["homeRow.portraitTileHeight"] = (() => Metrics.HomeRow.PortraitTileHeight, v => Metrics.HomeRow.PortraitTileHeight = v),
            ["homeRow.tileGap"] = (() => Metrics.HomeRow.TileGap, v => Metrics.HomeRow.TileGap = v),
            ["homeRow.rowLeft"] = (() => Metrics.HomeRow.RowLeft, v => Metrics.HomeRow.RowLeft = v),
            ["homeRow.ringPad"] = (() => Metrics.HomeRow.RingPad, v => Metrics.HomeRow.RingPad = v),
            ["homeRow.cartridgeLift"] = (() => Metrics.HomeRow.CartridgeLift, v => Metrics.HomeRow.CartridgeLift = v),
            ["homeRow.groupGap"] = (() => Metrics.HomeRow.GroupGap, v => Metrics.HomeRow.GroupGap = v),
            ["shelf.tileWidth"] = (() => Metrics.Shelf.TileWidth, v => Metrics.Shelf.TileWidth = v),
            ["shelf.tileHeight"] = (() => Metrics.Shelf.TileHeight, v => Metrics.Shelf.TileHeight = v),
            ["shelf.coverWidth"] = (() => Metrics.Shelf.CoverWidth, v => Metrics.Shelf.CoverWidth = v),
            ["shelf.coverHeight"] = (() => Metrics.Shelf.CoverHeight, v => Metrics.Shelf.CoverHeight = v),
            ["shelf.tileGap"] = (() => Metrics.Shelf.TileGap, v => Metrics.Shelf.TileGap = v),
            ["shelf.bleed"] = (() => Metrics.Shelf.Bleed, v => Metrics.Shelf.Bleed = v),
            ["shelf.glowTop"] = (() => Metrics.Shelf.GlowTop, v => Metrics.Shelf.GlowTop = v),
            ["shelf.glowBottom"] = (() => Metrics.Shelf.GlowBottom, v => Metrics.Shelf.GlowBottom = v),
            ["coverGrid.cardInsets"] = (() => Metrics.CoverGrid.CardInsets, v => Metrics.CoverGrid.CardInsets = v),
            ["coverGrid.sideBleed"] = (() => Metrics.CoverGrid.SideBleed, v => Metrics.CoverGrid.SideBleed = v),
            ["coverGrid.topBleed"] = (() => Metrics.CoverGrid.TopBleed, v => Metrics.CoverGrid.TopBleed = v),
            ["coverGrid.tileMinWidth"] = (() => Metrics.CoverGrid.TileMinWidth, v => Metrics.CoverGrid.TileMinWidth = v),
            ["coverGrid.iconSize"] = (() => Metrics.CoverGrid.IconSize, v => Metrics.CoverGrid.IconSize = v),
            ["coverGrid.iconTileHeight"] = (() => Metrics.CoverGrid.IconTileHeight, v => Metrics.CoverGrid.IconTileHeight = v),
            ["list.rowHeight"] = (() => Metrics.List.RowHeight, v => Metrics.List.RowHeight = v),
            ["list.headerHeight"] = (() => Metrics.List.HeaderHeight, v => Metrics.List.HeaderHeight = v),
            ["list.indentWidth"] = (() => Metrics.List.IndentWidth, v => Metrics.List.IndentWidth = v),
            ["settings.railPlainRow"] = (() => Metrics.Settings.RailPlainRow, v => Metrics.Settings.RailPlainRow = v),
            ["settings.railSummaryRow"] = (() => Metrics.Settings.RailSummaryRow, v => Metrics.Settings.RailSummaryRow = v),
            ["settings.railMinRow"] = (() => Metrics.Settings.RailMinRow, v => Metrics.Settings.RailMinRow = v),
            ["settings.railMaxRow"] = (() => Metrics.Settings.RailMaxRow, v => Metrics.Settings.RailMaxRow = v),
            ["settings.hubCompactRow"] = (() => Metrics.Settings.HubCompactRow, v => Metrics.Settings.HubCompactRow = v),
            ["libraryRail.row"] = (() => Metrics.LibraryRail.Row, v => Metrics.LibraryRail.Row = v),
            ["libraryRail.gap"] = (() => Metrics.LibraryRail.Gap, v => Metrics.LibraryRail.Gap = v),
            ["libraryRail.header"] = (() => Metrics.LibraryRail.Header, v => Metrics.LibraryRail.Header = v),
            ["gameMenu.pad"] = (() => Metrics.GameMenu.Pad, v => Metrics.GameMenu.Pad = v),
            ["gameMenu.railWidth"] = (() => Metrics.GameMenu.RailWidth, v => Metrics.GameMenu.RailWidth = v),
            ["gameMenu.topBarHeight"] = (() => Metrics.GameMenu.TopBarHeight, v => Metrics.GameMenu.TopBarHeight = v),
            ["gameMenu.railTopLine"] = (() => Metrics.GameMenu.RailTopLine, v => Metrics.GameMenu.RailTopLine = v),
            ["gameMenu.footerHeight"] = (() => Metrics.GameMenu.FooterHeight, v => Metrics.GameMenu.FooterHeight = v),
            ["gameMenu.sidebarMinWidth"] = (() => Metrics.GameMenu.SidebarMinWidth, v => Metrics.GameMenu.SidebarMinWidth = v),
            ["gameMenu.sidebarMaxWidth"] = (() => Metrics.GameMenu.SidebarMaxWidth, v => Metrics.GameMenu.SidebarMaxWidth = v),
            ["gameMenu.sidebarInset"] = (() => Metrics.GameMenu.SidebarInset, v => Metrics.GameMenu.SidebarInset = v),
            ["gameMenu.resumeHeight"] = (() => Metrics.GameMenu.ResumeHeight, v => Metrics.GameMenu.ResumeHeight = v),
            ["gameMenu.actionTileHeight"] = (() => Metrics.GameMenu.ActionTileHeight, v => Metrics.GameMenu.ActionTileHeight = v),
            ["gameMenu.quickTileGap"] = (() => Metrics.GameMenu.QuickTileGap, v => Metrics.GameMenu.QuickTileGap = v),
            ["gameMenu.boardMinColumn"] = (() => Metrics.GameMenu.BoardMinColumn, v => Metrics.GameMenu.BoardMinColumn = v),
            ["gameMenu.boardMaxColumn"] = (() => Metrics.GameMenu.BoardMaxColumn, v => Metrics.GameMenu.BoardMaxColumn = v),
            ["gameMenu.boardColumnGap"] = (() => Metrics.GameMenu.BoardColumnGap, v => Metrics.GameMenu.BoardColumnGap = v),
            ["gameMenu.boardCardGap"] = (() => Metrics.GameMenu.BoardCardGap, v => Metrics.GameMenu.BoardCardGap = v),
            ["gameMenu.cardPadX"] = (() => Metrics.GameMenu.CardPadX, v => Metrics.GameMenu.CardPadX = v),
            ["gameMenu.cardPadY"] = (() => Metrics.GameMenu.CardPadY, v => Metrics.GameMenu.CardPadY = v),
            ["gameMenu.settingsDetailHeight"] = (() => Metrics.GameMenu.SettingsDetailHeight, v => Metrics.GameMenu.SettingsDetailHeight = v),
            ["gameMenu.settingsTopPad"] = (() => Metrics.GameMenu.SettingsTopPad, v => Metrics.GameMenu.SettingsTopPad = v),
            ["gameMenu.quickAppIconSize"] = (() => Metrics.GameMenu.QuickAppIconSize, v => Metrics.GameMenu.QuickAppIconSize = v),
            ["gameMenu.quickAppTileWidth"] = (() => Metrics.GameMenu.QuickAppTileWidth, v => Metrics.GameMenu.QuickAppTileWidth = v),
            ["gameMenu.quickPowerTileHeight"] = (() => Metrics.GameMenu.QuickPowerTileHeight, v => Metrics.GameMenu.QuickPowerTileHeight = v),
            ["gameMenu.quickSliderKnobSize"] = (() => Metrics.GameMenu.QuickSliderKnobSize, v => Metrics.GameMenu.QuickSliderKnobSize = v),
            ["gameMenu.quickSliderBarHeight"] = (() => Metrics.GameMenu.QuickSliderBarHeight, v => Metrics.GameMenu.QuickSliderBarHeight = v),
            ["achievementPopup.edge"] = (() => Metrics.AchievementPopup.Edge, v => Metrics.AchievementPopup.Edge = v),
            ["achievementPopup.side"] = (() => Metrics.AchievementPopup.Side, v => Metrics.AchievementPopup.Side = v),
            ["keyPicker.keySize"] = (() => Metrics.KeyPicker.KeySize, v => Metrics.KeyPicker.KeySize = v),
            ["keyPicker.gap"] = (() => Metrics.KeyPicker.Gap, v => Metrics.KeyPicker.Gap = v),
            ["shell.contentTop"] = (() => Metrics.Shell.ContentTop, v => Metrics.Shell.ContentTop = v),
            ["shell.contentBottom"] = (() => Metrics.Shell.ContentBottom, v => Metrics.Shell.ContentBottom = v),
            ["shell.bladeWidth"] = (() => Metrics.Shell.BladeWidth, v => Metrics.Shell.BladeWidth = v),
            ["shell.bladeCurve"] = (() => Metrics.Shell.BladeCurve, v => Metrics.Shell.BladeCurve = v),
        };

        // The compiled values, taken as this class is first used: every write to a token goes through it, so they are
        // read before any theme's value is applied. A live rebuild puts them back before it applies the next theme's, so
        // nothing a previous theme set lingers. The accent family and the highlight aren't here: Appearance owns them.
        // (After the tables above: static fields are set in the order they are written.)
        private static readonly Dictionary<string, Color> CompiledColors = Compiled(ColorTokens, name => !TokenValues.IsAppliedLive(name));
        // The focus ring's radius is worked out from radiusMedium and ringGap unless a theme gives it: put back as a
        // number, it would stay 11 whatever the next theme does to those two.
        private static readonly TokenTable<double> Numbers = new(NumberTokens, _ => true,
            new Dictionary<string, Func<bool>>(StringComparer.Ordinal) { ["focusRingRadius"] = Shape.DeriveFocusRingRadius });

        private static Dictionary<string, T> Compiled<T>(Dictionary<string, (Func<T> Get, Action<T> Set)> tokens, Func<string, bool> include)
        {
            var values = new Dictionary<string, T>(StringComparer.Ordinal);
            foreach (var (name, token) in tokens)
                if (include(name)) values[name] = token.Get();
            return values;
        }

        /// <summary>
        /// Gives every token but the accent family and the highlight its compiled value again (Scarlett Default's), before
        /// a live rebuild applies the next theme's values. Returns how many changed. UI thread, with no shell drawn from them
        /// afterwards until the next one is built.
        /// </summary>
        internal static int ResetToCompiled()
        {
            int changed = 0;
            foreach (var (name, value) in CompiledColors)
                if (SetColor(name, value)) changed++;
            changed += Numbers.ResetToCompiled();
            return changed;
        }
    }

    /// <summary>
    /// Applies a theme's token values (docs/layout-renderer.md, "Token values"), in two ways. While Scarlett runs, only the
    /// accent family and the highlight change (<see cref="Apply"/>), through <see cref="Appearance"/>, the path the
    /// player's own color choices take, so everything drawn with the shared brushes changes at once; the other values a
    /// switch would change are logged as applying on the next start. At start-up, before any window is built, every
    /// other token gets the theme's value (<see cref="ApplyAtStart"/>), into the same static properties the compiled
    /// values are in, so the shell, the XAML resources and every screen are built with them; the background family the
    /// player picked for the theme goes over them (<see cref="BackgroundChoice"/>) unless the pick is the theme's own.
    /// Applying Scarlett Default (whose theme.json holds the compiled values and leaves the accent family and the
    /// highlight to the player) changes nothing but that background. The values the frame counter overlay draws with
    /// follow the same statics; the Command Center widget, a process of its own, is handed its share
    /// (<see cref="WidgetTheme"/>). UI thread only.
    /// </summary>
    internal static class PackageTokens
    {
        /// <summary>
        /// At launch, before the XAML resources are installed and any window is built: gives every token the value the
        /// theme this start draws (<paramref name="loaded"/>, from Extensions.ActiveTheme, which loaded and validated it
        /// once) sets, except the accent family and the highlight, which <see cref="Apply"/> applies when the shell draws
        /// the theme. A token that already has the value isn't written; a value the theme gives that can't be used was
        /// left out when it was loaded, so the token keeps the value of the theme it builds on (in the end Scarlett
        /// Default's), and the error is logged by the shell with the load's other problems. Then the background the
        /// player picked for the theme (<see cref="ApplyBackground"/>). For Scarlett Default (null), whose values are the
        /// compiled ones, only a background picked for it changes anything; with its own, start-up does no more than before.
        /// </summary>
        public static void ApplyAtStart(ThemeLoadResult? loaded)
        {
            long started = Stopwatch.GetTimestamp();
            var theme = loaded?.Theme is { } given && given.Id != ThemeLoader.DefaultId && !loaded.Rejected ? given : null;
            int changed = theme != null ? ApplyValues(theme) : 0;
            changed += ApplyBackground();
            if (theme == null && changed == 0) return;
            DebugLogger.Log($"[Layout] tokens: {theme?.Id ?? ThemeLoader.DefaultId}'s values applied at start, background {Appearance.Background}, " +
                $"{changed} changed, in {Stopwatch.GetElapsedTime(started).TotalMilliseconds:0.0} ms");
            PublishToWidget();
        }

        /// <summary>
        /// A live rebuild (docs/theme-packages.md, section 3, step 2), before the next shell is built: every token gets its
        /// compiled value back, then the values of the theme it draws (<paramref name="loaded"/>, null for Scarlett
        /// Default) as <see cref="ApplyAtStart"/> gives them, and any theme's accent family and highlight are taken off
        /// (the new shell applies its theme's, which show where the Theme entry is the choice: decision 3). The background
        /// picked for that theme goes over its values, and when the background family changed, Palette.Changed tells
        /// what keeps its own copy of a colour. The widget is sent the new values. Returns how many token values changed.
        /// </summary>
        public static int ApplyLive(ThemeLoadResult? loaded)
        {
            var before = BackgroundNow();
            int changed = LayoutTokens.ResetToCompiled();
            _startId = null;
            _atStart = TokenValues.None;
            if (loaded?.Theme is { } theme && theme.Id != ThemeLoader.DefaultId && !loaded.Rejected) changed += ApplyValues(theme);
            changed += ApplyBackground();
            if (!BackgroundNow().SequenceEqual(before)) Palette.BackgroundChanged();
            // Publishes to the widget, with the values above.
            RestoreDefault();
            return changed;
        }

        /// <summary>
        /// The background family the player picked for the theme in use (Appearance.Background), over the values the theme
        /// gave (or the compiled ones): nothing to do where the Theme entry is the choice and the theme gives a background,
        /// so its own shows. Scarlett's own background is the compiled one; a tint is worked out by
        /// <see cref="BackgroundChoice"/>. Returns how many token values changed.
        /// </summary>
        private static int ApplyBackground()
        {
            Appearance.ThemeGivesBackground = BackgroundChoice.Gives(_atStart.ColorValues);
            _background = BackgroundChoice.None;
            if (Appearance.ThemeBackgroundShows) return 0;
            string choice = Appearance.Background;
            var family = BackgroundChoice.Family(choice);
            int changed = 0;
            foreach (var (name, argb) in family)
                if (LayoutTokens.SetColor(name, Palette.Argb(argb))) changed++;
            // The widget's own values are Scarlett's: it is sent a tint only.
            if (BackgroundChoice.IsTint(choice)) _background = family;
            return changed;
        }

        /// <summary>The background family's values in use, in order.</summary>
        private static Color?[] BackgroundNow() => BackgroundChoice.Tokens.Select(LayoutTokens.ColorToken).ToArray();

        /// <summary>
        /// The background family a choice gives under the theme in use, by token name, for a preview of a choice not made
        /// yet: the Theme entry the theme's own (Scarlett's where it leaves a token out), any other the choice's.
        /// </summary>
        public static IReadOnlyDictionary<string, uint> BackgroundOf(string choice) =>
            ThemeColorChoice.Shows(choice, Appearance.ThemeGivesBackground) ? BackgroundChoice.ThemeFamily(_atStart.ColorValues) : BackgroundChoice.Family(choice);

        /// <summary>Gives every token but the accent family and the highlight <paramref name="theme"/>'s value; returns how many changed.</summary>
        private static int ApplyValues(LoadedTheme theme)
        {
            var values = TokenValues.From(theme.Tokens);
            int changed = 0;
            foreach (var (name, argb) in values.ColorValues)
                if (!TokenValues.IsAppliedLive(name) && LayoutTokens.SetColor(name, Palette.Argb(argb))) changed++;
            foreach (var (name, number) in values.Numbers)
                if (LayoutTokens.SetNumber(name, number)) changed++;
            _startId = theme.Id;
            _atStart = values;
            return changed;
        }

        /// <summary>
        /// Applies <paramref name="theme"/>'s accent family and highlight now, and logs once how many of its other values
        /// differ from the ones in use: those wait for the next start.
        /// </summary>
        public static void Apply(LoadedTheme theme)
        {
            var values = TokenValues.From(theme.Tokens);
            Appearance.UseThemeColors(ColorOf(values, "accent"), ColorOf(values, "accentMuted"), ColorOf(values, "accentDim"), ColorOf(values, "focusRing"));
            _liveId = theme.Id;
            _live = values;
            PublishToWidget();
            LogWaiting(theme.Id, values);
        }

        /// <summary>
        /// Takes any theme's values off the accent family and the highlight: the player's own choices show again. With
        /// Scarlett Default's <paramref name="scarlettDefault"/>, how many of its values differ from the ones in use (a
        /// theme's, applied at start) is logged as waiting for the next start.
        /// </summary>
        public static void RestoreDefault(LoadedTheme? scarlettDefault = null)
        {
            Appearance.UseThemeColors(null, null, null, null);
            _liveId = null;
            _live = TokenValues.None;
            PublishToWidget();
            if (scarlettDefault != null) LogWaiting(scarlettDefault.Id, TokenValues.From(scarlettDefault.Tokens));
        }

        // The theme applied at launch and its values, the theme applied now and its values (its accent family and
        // highlight are the ones shown), and the tint the player picked for the background, if they did: what the
        // Command Center widget is sent.
        private static string? _startId, _liveId;
        private static TokenValues _atStart = TokenValues.None, _live = TokenValues.None;
        private static IReadOnlyDictionary<string, uint> _background = BackgroundChoice.None;

        /// <summary>
        /// Hands the widget's share of the values in use to the widget's link (docs/layout-renderer.md, "The overlay and
        /// the widget"), which writes it with the next state it writes anyway. Under Scarlett Default there is nothing
        /// to hand over, so state.json stays as it was.
        /// </summary>
        private static void PublishToWidget()
        {
            // Decision 3: the theme's accent family, highlight and background only where the Theme entry is the choice;
            // the tint the player picked for the background over the theme's.
            var held = ThemeColorChoice.HeldBack(Appearance.ThemeAccentShows, Appearance.ThemeHighlightShows, Appearance.ThemeBackgroundShows);
            CommandCenterBridge.Theme = TokenValues.ForWidget(_startId, _atStart.Without(held).With(_background), _liveId, _live.Without(held));
        }

        /// <summary>The player changed an accent or highlight choice: the widget is sent the theme's colours that now show, and no others.</summary>
        public static void ChoicesChanged()
        {
            if (_liveId != null) PublishToWidget();
        }

        /// <summary>One log line for a switch whose theme sets token values other than those in use: they apply on the next start.</summary>
        private static void LogWaiting(string themeId, TokenValues values)
        {
            int waiting = 0;
            foreach (var (name, argb) in values.ColorValues)
                if (!TokenValues.IsAppliedLive(name) && LayoutTokens.Differs(name, argb)) waiting++;
            foreach (var (name, number) in values.Numbers)
                if (LayoutTokens.Differs(name, number)) waiting++;
            if (waiting > 0)
                DebugLogger.Log($"[Layout] tokens: {themeId} gives {waiting} other token value{(waiting == 1 ? "" : "s")} than the ones in use; they apply on the next start");
        }

        private static Color? ColorOf(TokenValues values, string name) => values.Color(name) is uint argb ? Palette.Argb(argb) : null;
    }
}
