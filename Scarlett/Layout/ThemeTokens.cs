using Scarlett.Theming;
using System;
using System.Collections.Generic;

namespace Scarlett.Layout
{
    /// <summary>
    /// The token values a loaded theme gives (theme.json's <c>colors</c>, <c>type</c>, <c>radii</c>, <c>durations</c> and
    /// <c>measures</c>), read into numbers: colors as ARGB, everything else in pixels or milliseconds. Only values the
    /// validator accepts are kept, so a bad one is never applied. Free of XAML; the app applies them
    /// (PackageTokens, in Layout/Rendering/LayoutTokens.cs).
    /// </summary>
    internal sealed class TokenValues
    {
        /// <summary>
        /// The tokens a theme changes while Scarlett runs (the accent family and the highlight, through the same path as
        /// the player's own color choices). Every other token is applied once, at start-up, before the shell is built.
        /// </summary>
        public static readonly IReadOnlyList<string> AppliedLive = new[] { "accent", "accentMuted", "accentDim", "focusRing" };

        public static readonly TokenValues None = new(new Dictionary<string, uint>(), new Dictionary<string, double>());

        /// <summary>Color tokens by name, as ARGB.</summary>
        public IReadOnlyDictionary<string, uint> ColorValues { get; }

        /// <summary>Type sizes, radii and measures in pixels and durations in milliseconds, by name.</summary>
        public IReadOnlyDictionary<string, double> Numbers { get; }

        private TokenValues(IReadOnlyDictionary<string, uint> colors, IReadOnlyDictionary<string, double> numbers)
        {
            ColorValues = colors;
            Numbers = numbers;
        }

        /// <summary>The colors that follow a theme's <c>background</c> where the same theme doesn't set them itself.</summary>
        public static readonly IReadOnlyList<string> FollowingBackground = new[] { "backgroundPlain", "artWash" };

        /// <summary>
        /// For one theme of a chain, after its own <paramref name="values"/> of <paramref name="section"/> are merged over
        /// its base's: where it sets a usable <c>background</c> and not one of <see cref="FollowingBackground"/>, that one
        /// takes its background too, so a theme that only says how dark its screens are colours every tab (the Library and
        /// Friends sit on backgroundPlain, Game Pass and the Store on artWash) rather than keeping its base's.
        /// </summary>
        public static void FollowBackground(string section, IReadOnlyDictionary<string, LayoutValue> values, Dictionary<string, LayoutValue> merged)
        {
            if (!values.TryGetValue("background", out var background) || !Fits(section, "background", background)) return;
            foreach (var name in FollowingBackground)
                if (!values.ContainsKey(name)) merged[name] = background;
        }

        /// <summary>Reads a theme's merged token sections, keeping the values that are valid for their token.</summary>
        public static TokenValues From(IReadOnlyDictionary<string, IReadOnlyDictionary<string, LayoutValue>> sections)
        {
            var colors = new Dictionary<string, uint>(StringComparer.Ordinal);
            var numbers = new Dictionary<string, double>(StringComparer.Ordinal);
            foreach (var (section, tokens) in sections)
            {
                if (!LayoutCatalog.TokenSections.TryGetValue(section, out var kind)) continue;
                foreach (var (name, value) in tokens)
                {
                    if (!Fits(section, name, value)) continue;
                    if (kind == TokenKind.Color)
                    {
                        if (LayoutValues.TryParseColor(value.Text, out uint argb)) colors[name] = argb;
                    }
                    else numbers[name] = value.Number;
                }
            }
            return colors.Count == 0 && numbers.Count == 0 ? None : new TokenValues(colors, numbers);
        }

        /// <summary>
        /// Whether <paramref name="value"/> can be <paramref name="name"/>'s in theme.json's <paramref name="section"/>: the
        /// section is one Scarlett reads, the name is a token of its kind, and the value is a color for a color token or a
        /// number of zero or more for any other. The loader keeps only such values, so a bad one leaves the base's value.
        /// </summary>
        public static bool Fits(string section, string name, LayoutValue value)
        {
            if (!LayoutCatalog.TokenSections.TryGetValue(section, out var kind)) return false;
            if (!LayoutCatalog.Tokens.TryGetValue(name, out var tokenKind) || tokenKind != kind) return false;
            return kind == TokenKind.Color
                ? value.IsString && LayoutValues.TryParseColor(value.Text, out _)
                : value.IsNumber && value.Number >= 0 && double.IsFinite(value.Number);
        }

        /// <summary>These values without the colours named (the widget isn't sent a theme colour the player's choice replaces).</summary>
        public TokenValues Without(IReadOnlyCollection<string> colors)
        {
            if (colors.Count == 0) return this;
            var kept = new Dictionary<string, uint>(StringComparer.Ordinal);
            foreach (var (name, argb) in ColorValues)
                if (!Contains(colors, name)) kept[name] = argb;
            return kept.Count == 0 && Numbers.Count == 0 ? None : new TokenValues(kept, Numbers);
        }

        /// <summary>These values with <paramref name="colors"/> over them (the widget is sent the background the player picked).</summary>
        public TokenValues With(IReadOnlyDictionary<string, uint> colors)
        {
            if (colors.Count == 0) return this;
            var merged = new Dictionary<string, uint>(ColorValues, StringComparer.Ordinal);
            foreach (var (name, argb) in colors) merged[name] = argb;
            return new TokenValues(merged, Numbers);
        }

        private static bool Contains(IReadOnlyCollection<string> names, string name)
        {
            foreach (var n in names)
                if (n == name) return true;
            return false;
        }

        /// <summary>The color a token is given, when it is.</summary>
        public uint? Color(string name) => ColorValues.TryGetValue(name, out var argb) ? argb : null;

        /// <summary>The tokens this theme sets that apply only at start-up (all but <see cref="AppliedLive"/>), by name, in a stable order.</summary>
        public List<string> AppliedAtStart()
        {
            var names = new List<string>();
            foreach (var name in ColorValues.Keys)
                if (!IsAppliedLive(name)) names.Add(name);
            names.AddRange(Numbers.Keys);
            names.Sort(StringComparer.Ordinal);
            return names;
        }

        /// <summary>
        /// What the Command Center widget is sent of the themes' values in use (<see cref="WidgetTheme"/>): of
        /// <paramref name="atStart"/>, the theme applied at launch, the values applied then (all but the accent family and
        /// the highlight); of <paramref name="live"/>, the theme applied now, the accent family and highlight it gives,
        /// which are shown over the player's choices. Null when neither gives a value the widget takes, as under Scarlett
        /// Default: the widget then keeps its own values and the player's choices, as before.
        /// </summary>
        public static WidgetTheme? ForWidget(string? startId, TokenValues atStart, string? liveId, TokenValues live)
        {
            var colors = new List<KeyValuePair<string, uint>>();
            foreach (var (name, argb) in atStart.ColorValues)
                if (!IsAppliedLive(name)) colors.Add(new(name, argb));
            bool fromLive = false;
            foreach (var name in AppliedLive)
                if (live.Color(name) is uint argb) { colors.Add(new(name, argb)); fromLive = true; }
            return WidgetTheme.From((fromLive ? liveId : startId) ?? "", colors, atStart.Numbers);
        }

        public static bool IsAppliedLive(string name)
        {
            foreach (var applied in AppliedLive)
                if (applied == name) return true;
            return false;
        }
    }
}
