using System;
using System.Collections.Generic;
using System.Globalization;
using System.Text.Json;

namespace Scarlett.Plugins
{
    internal enum PluginRowType { Heading, Text, Value, Toggle, Choice, Slider, Button }

    /// <summary>
    /// One row of a plugin's Quick access tab, checked (docs/plugins.md, "Quick access rows"). Which fields mean
    /// something depends on <see cref="Type"/>: <see cref="Text"/> for a heading, a text and a value's live text;
    /// <see cref="Label"/> for everything with a name; <see cref="Number"/> for a toggle (0 or 1), a choice (the
    /// index) and a slider.
    /// </summary>
    internal sealed record PluginRow(
        PluginRowType Type,
        string? Id = null,
        string? Label = null,
        string? Text = null,
        string? Detail = null,
        double Number = 0,
        IReadOnlyList<string>? Options = null,
        double Min = 0,
        double Max = 0,
        double Step = 0,
        string? Unit = null)
    {
        public bool IsOn => Number != 0;

        /// <summary>Whether the controller can land on the row.</summary>
        public bool Focusable => Type is PluginRowType.Toggle or PluginRowType.Choice or PluginRowType.Slider or PluginRowType.Button;

        /// <summary>
        /// Whether another row is drawn the same way, so the new one's value can be put into the old one's control: the
        /// same type, id, label, detail, options and range.
        /// </summary>
        public bool SameShape(PluginRow other) =>
            Type == other.Type && Id == other.Id && Label == other.Label && Detail == other.Detail && Unit == other.Unit
            && Min == other.Min && Max == other.Max && Step == other.Step
            && (Type != PluginRowType.Choice || SameOptions(Options, other.Options))
            // A heading and a text are their text: a different one is a different row.
            && (Type is not (PluginRowType.Heading or PluginRowType.Text) || Text == other.Text);

        private static bool SameOptions(IReadOnlyList<string>? a, IReadOnlyList<string>? b)
        {
            if (a == null || b == null) return a == b;
            if (a.Count != b.Count) return false;
            for (int i = 0; i < a.Count; i++)
                if (a[i] != b[i]) return false;
            return true;
        }
    }

    /// <summary>
    /// Reads the rows a plugin's <c>rows()</c> returned, as JSON, into rows Scarlett can draw. A row that doesn't fit the
    /// schema is dropped and the first reason is returned, for the plugin's last error; the rest are kept. No XAML:
    /// linked into the tests.
    /// </summary>
    internal static class PluginRows
    {
        public const int MaxText = 120, MaxLongText = 300, MaxId = 32, MinOptions = 2, MaxOptions = 8;

        /// <summary>Whether two lists of rows are drawn the same way, row for row.</summary>
        public static bool SameShape(IReadOnlyList<PluginRow> a, IReadOnlyList<PluginRow> b)
        {
            if (a.Count != b.Count) return false;
            for (int i = 0; i < a.Count; i++)
                if (!a[i].SameShape(b[i])) return false;
            return true;
        }

        public static IReadOnlyList<PluginRow> Parse(string json, out string? problem)
        {
            problem = null;
            var rows = new List<PluginRow>();
            JsonDocument document;
            try
            {
                document = JsonDocument.Parse(json, new JsonDocumentOptions { MaxDepth = 8 });
            }
            catch (JsonException)
            {
                problem = "rows() didn't return an array of rows.";
                return rows;
            }
            using (document)
            {
                if (document.RootElement.ValueKind != JsonValueKind.Array)
                {
                    problem = "rows() didn't return an array of rows.";
                    return rows;
                }
                var ids = new HashSet<string>(StringComparer.Ordinal);
                int index = 0;
                foreach (var item in document.RootElement.EnumerateArray())
                {
                    if (rows.Count == PluginLimits.RowsPerTab)
                    {
                        problem ??= $"A tab shows at most {PluginLimits.RowsPerTab} rows; the rest are left out.";
                        break;
                    }
                    var row = Row(item, out string? why);
                    if (row?.Id != null && !ids.Add(row.Id))
                    {
                        row = null;
                        why = $"the id \"{item.GetProperty("id").GetString()}\" is used by an earlier row";
                    }
                    if (row == null) problem ??= $"Row {index} was left out: {why}.";
                    else rows.Add(row);
                    index++;
                }
            }
            return rows;
        }

        private static PluginRow? Row(JsonElement e, out string? why)
        {
            why = null;
            if (e.ValueKind != JsonValueKind.Object)
            {
                why = "a row is an object with a type";
                return null;
            }
            string? type = Text(e, "type", 16);
            switch (type)
            {
                case "heading":
                case "text":
                    {
                        string? text = Text(e, "text", type == "text" ? MaxLongText : MaxText);
                        if (text == null) { why = $"a {type} row needs \"text\""; return null; }
                        return new PluginRow(type == "heading" ? PluginRowType.Heading : PluginRowType.Text, Text: text);
                    }
                case "value":
                    {
                        string? label = Text(e, "label", MaxText);
                        if (label == null) { why = "a value row needs \"label\""; return null; }
                        return new PluginRow(PluginRowType.Value, Label: label, Text: Display(e, "value") ?? "");
                    }
                case "toggle":
                    {
                        if (!Named(e, type, out var id, out var label, out why)) return null;
                        bool on = e.TryGetProperty("value", out var v) && v.ValueKind == JsonValueKind.True;
                        return new PluginRow(PluginRowType.Toggle, id, label, Detail: Text(e, "detail", MaxText), Number: on ? 1 : 0);
                    }
                case "choice":
                    {
                        if (!Named(e, type, out var id, out var label, out why)) return null;
                        var options = new List<string>();
                        if (e.TryGetProperty("options", out var list) && list.ValueKind == JsonValueKind.Array)
                            foreach (var option in list.EnumerateArray())
                                options.Add(option.ValueKind == JsonValueKind.String ? Cut(option.GetString()!, MaxText) : "");
                        if (options.Count is < MinOptions or > MaxOptions || options.Contains(""))
                        {
                            why = $"a choice row needs \"options\": {MinOptions} to {MaxOptions} texts";
                            return null;
                        }
                        int value = Number(e, "value") is double n ? (int)Math.Clamp(Math.Round(n), 0, options.Count - 1) : 0;
                        return new PluginRow(PluginRowType.Choice, id, label, Detail: Text(e, "detail", MaxText), Number: value, Options: options);
                    }
                case "slider":
                    {
                        if (!Named(e, type, out var id, out var label, out why)) return null;
                        if (Number(e, "min") is not double min || Number(e, "max") is not double max || Number(e, "step") is not double step
                            || !(max > min) || !(step > 0) || (max - min) / step > 10_000)
                        {
                            why = "a slider row needs \"min\" below \"max\" and a \"step\" above 0 that splits the range into at most 10,000 steps";
                            return null;
                        }
                        double value = Snap(Number(e, "value") ?? min, min, max, step);
                        return new PluginRow(PluginRowType.Slider, id, label, Detail: Text(e, "detail", MaxText), Number: value,
                            Min: min, Max: max, Step: step, Unit: Text(e, "unit", 16));
                    }
                case "button":
                    {
                        if (!Named(e, type, out var id, out var label, out why)) return null;
                        return new PluginRow(PluginRowType.Button, id, label, Detail: Text(e, "detail", MaxText));
                    }
                default:
                    why = "\"type\" is heading, text, value, toggle, choice, slider or button";
                    return null;
            }
        }

        /// <summary>A slider's value on its steps from <paramref name="min"/>, within its range.</summary>
        public static double Snap(double value, double min, double max, double step)
        {
            if (double.IsNaN(value)) return min;
            double snapped = min + Math.Round((Math.Clamp(value, min, max) - min) / step) * step;
            // Rounded to the step's own decimals, so 0.1 steps don't show 0.30000000000000004.
            return Math.Round(Math.Clamp(snapped, min, max), Decimals(step));
        }

        private static int Decimals(double step)
        {
            for (int d = 0; d < 6; d++)
                if (Math.Abs(step * Math.Pow(10, d) - Math.Round(step * Math.Pow(10, d))) < 1e-9) return d;
            return 6;
        }

        /// <summary>A slider's value as text: as many decimals as its step, then its unit.</summary>
        public static string Format(PluginRow row) =>
            row.Number.ToString("F" + Decimals(row.Step), CultureInfo.CurrentCulture) + (row.Unit is { Length: > 0 } unit ? " " + unit : "");

        private static bool Named(JsonElement e, string type, out string id, out string label, out string? why)
        {
            id = e.TryGetProperty("id", out var i) && i.ValueKind == JsonValueKind.String ? i.GetString()! : "";
            label = Text(e, "label", MaxText) ?? "";
            why = !IsId(id) ? $"a {type} row needs an \"id\" of 1 to {MaxId} letters, digits, - and _"
                : label.Length == 0 ? $"a {type} row needs \"label\""
                : null;
            return why == null;
        }

        public static bool IsId(string id)
        {
            if (id.Length is 0 or > MaxId) return false;
            foreach (char c in id)
                if (c is not (>= 'a' and <= 'z' or >= 'A' and <= 'Z' or >= '0' and <= '9' or '-' or '_')) return false;
            return true;
        }

        private static string? Text(JsonElement e, string field, int max) =>
            e.TryGetProperty(field, out var value) && value.ValueKind == JsonValueKind.String && value.GetString() is { Length: > 0 } text
                ? Cut(text, max) : null;

        /// <summary>A value row's live text: a text as written, a number or a yes/no shown as text.</summary>
        private static string? Display(JsonElement e, string field)
        {
            if (!e.TryGetProperty(field, out var value)) return null;
            return value.ValueKind switch
            {
                JsonValueKind.String => Cut(value.GetString()!, MaxText),
                JsonValueKind.Number => value.GetDouble().ToString(CultureInfo.CurrentCulture),
                JsonValueKind.True => "On",
                JsonValueKind.False => "Off",
                _ => null,
            };
        }

        private static double? Number(JsonElement e, string field) =>
            e.TryGetProperty(field, out var value) && value.ValueKind == JsonValueKind.Number && value.TryGetDouble(out double n) && double.IsFinite(n) ? n : null;

        private static string Cut(string text, int max)
        {
            text = text.ReplaceLineEndings(" ");
            if (text.Length <= max) return text;
            // Never between the two halves of a surrogate pair.
            int end = char.IsHighSurrogate(text[max - 1]) ? max - 1 : max;
            return text[..end] + "…";
        }
    }
}
