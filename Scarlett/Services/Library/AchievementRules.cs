using Scarlett.Models;
using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text.Json;

namespace Scarlett.Services.Library
{
    // Achievements: what the stores' answers mean, the record Scarlett keeps of unlocks, and what counts as a new one.
    // No WinUI here: PlayStats reads the stores and the files, this decides; the tests run it as it is.

    /// <summary>
    /// One achievement as its store has it. <see cref="Id"/> is the store's own name for it (Steam's API name, Epic's
    /// name, Xbox's id), the same in every language, so a record of it never changes with the display language.
    /// <see cref="Current"/> and <see cref="Target"/> are the store's progress towards it, only where the store keeps one.
    /// </summary>
    internal sealed record Achievement(string Id, string Name, string Description, bool Unlocked, DateTimeOffset? UnlockedAt, bool Hidden,
        string? IconUrl = null, string? LockedIconUrl = null, double? Current = null, double? Target = null)
    {
        /// <summary>A locked achievement with progress the store keeps ("12 of 50").</summary>
        public bool ShowsProgress => !Unlocked && Current is double && Target is double t && t > 0;
    }

    /// <summary>Steam's achievement data: its stats cache, its picture links, and its Web API's answer.</summary>
    internal static class SteamAchievementData
    {
        /// <summary>The first individual account's 64-bit Steam ID; the 32-bit account number is added to it.</summary>
        private const long SteamId64Base = 76561197960265728;
        private const string IconBase = "https://cdn.akamai.steamstatic.com/steamcommunity/public/images/apps/";

        /// <summary>The 64-bit Steam ID of the account whose userdata folder is <paramref name="accountId"/>, or null.</summary>
        public static string? SteamId64(string? accountId) =>
            long.TryParse(accountId, NumberStyles.None, CultureInfo.InvariantCulture, out var n) && n is >= 0 and <= uint.MaxValue
                ? (SteamId64Base + n).ToString(CultureInfo.InvariantCulture) : null;

        /// <summary>
        /// The picture for a schema's <c>icon</c> or <c>icon_gray</c>: the value is a file name (usually a hash with its
        /// extension) in Steam's community image folder for the app. A value without an extension is a bare hash; those
        /// are JPEGs.
        /// </summary>
        public static string? IconUrl(string app, string? file)
        {
            if (string.IsNullOrWhiteSpace(file) || string.IsNullOrEmpty(app)) return null;
            file = file.Trim();
            if (file.StartsWith("https://", StringComparison.OrdinalIgnoreCase) || file.StartsWith("http://", StringComparison.OrdinalIgnoreCase)) return file;
            string name = file[(file.LastIndexOf('/') + 1)..];
            return IconBase + app + "/" + file + (name.Contains('.') ? "" : ".jpg");
        }

        /// <summary>
        /// The achievements in a schema's <c>stats</c> node, with the user's unlocks from their stats cache's <c>cache</c>
        /// node (null: none cached). Each stat of type bits holds up to 32 achievements; its value's bit n is achievement
        /// n. Progress is only given where the schema says which stat counts towards it and the user's cache has that
        /// stat: nothing is made up.
        /// </summary>
        public static List<Achievement> FromStats(string app, Dictionary<string, object> stats, Dictionary<string, object>? user, string language = "english")
        {
            var list = new List<Achievement>();
            foreach (var (statId, statObj) in stats)
            {
                if (statObj is not Dictionary<string, object> stat || stat.GetValueOrDefault("bits") is not Dictionary<string, object> bits) continue;
                var mineStat = user?.GetValueOrDefault(statId) as Dictionary<string, object>;
                long data = mineStat?.GetValueOrDefault("data") is int d ? (uint)d : 0;
                var times = mineStat?.GetValueOrDefault("AchievementTimes") as Dictionary<string, object>;
                foreach (var (bitId, bitObj) in bits.OrderBy(b => int.TryParse(b.Key, out var n) ? n : 0))
                {
                    if (bitObj is not Dictionary<string, object> bit || !int.TryParse(bitId, out var index)) continue;
                    var display = bit.GetValueOrDefault("display") as Dictionary<string, object>;
                    string? apiName = bit.GetValueOrDefault("name") as string;
                    string id = apiName is { Length: > 0 } ? apiName : $"{statId}_{bitId}";
                    string name = Localized(display?.GetValueOrDefault("name")) ?? apiName ?? "Achievement";
                    string desc = Localized(display?.GetValueOrDefault("desc")) ?? "";
                    bool hidden = display?.GetValueOrDefault("hidden") is int h && h != 0 || display?.GetValueOrDefault("hidden") is "1";
                    bool unlocked = (data >> index & 1) == 1;
                    DateTimeOffset? at = unlocked && times?.GetValueOrDefault(bitId) is int t && t != 0 ? DateTimeOffset.FromUnixTimeSeconds((uint)t) : null;
                    var (current, target) = Progress(bit, stats, user);
                    list.Add(new Achievement(id, name, desc, unlocked, at, hidden,
                        IconUrl(app, display?.GetValueOrDefault("icon") as string),
                        IconUrl(app, display?.GetValueOrDefault("icon_gray") as string),
                        current, target));
                }
            }
            return list;

            // A language the game wasn't translated into can be missing or empty in the schema.
            static string? Text(Dictionary<string, object> langs, string code) =>
                langs.GetValueOrDefault(code) is string { Length: > 0 } s ? s : null;

            string? Localized(object? node) => node switch
            {
                string s => s,
                Dictionary<string, object> langs => Text(langs, language) ?? Text(langs, "english") ?? langs.Values.OfType<string>().FirstOrDefault(),
                _ => null,
            };
        }

        /// <summary>
        /// A bit's progress: its <c>progress</c> block names a stat (<c>value.operand1</c>, read as the stat's value) and the
        /// target (<c>max_val</c>). Null unless the stat is in the schema and the user's cache has a value for it.
        /// </summary>
        private static (double? Current, double? Target) Progress(Dictionary<string, object> bit, Dictionary<string, object> stats, Dictionary<string, object>? user)
        {
            if (user == null || bit.GetValueOrDefault("progress") is not Dictionary<string, object> progress) return (null, null);
            if (progress.GetValueOrDefault("value") is not Dictionary<string, object> value || value.GetValueOrDefault("operand1") is not string statName || statName.Length == 0) return (null, null);
            if (value.GetValueOrDefault("operation") is string op && !op.Equals("statvalue", StringComparison.OrdinalIgnoreCase)) return (null, null);
            if (Number(progress.GetValueOrDefault("max_val")) is not double target || target <= 0) return (null, null);
            foreach (var (statId, statObj) in stats)
                if (statObj is Dictionary<string, object> stat && stat.GetValueOrDefault("name") is string n && n.Equals(statName, StringComparison.OrdinalIgnoreCase))
                    return user.GetValueOrDefault(statId) is Dictionary<string, object> mine && Number(mine.GetValueOrDefault("data")) is double current
                        ? (Math.Min(current, target), target) : (null, null);
            return (null, null);
        }

        private static double? Number(object? v) => v switch
        {
            int i => i,
            long l => l,
            float f when float.IsFinite(f) => f,
            double d when double.IsFinite(d) => d,
            string s when double.TryParse(s, NumberStyles.Float, CultureInfo.InvariantCulture, out var p) => p,
            _ => null,
        };

        /// <summary>
        /// The unlocked achievements in an <c>ISteamUserStats/GetPlayerAchievements</c> answer (API name → unlock time, when
        /// given), or null when the answer isn't a successful one (a private profile, a game without stats).
        /// </summary>
        public static Dictionary<string, DateTimeOffset?>? ParsePlayerAchievements(string json)
        {
            try
            {
                using var doc = JsonDocument.Parse(json);
                if (!doc.RootElement.TryGetProperty("playerstats", out var stats) || stats.ValueKind != JsonValueKind.Object) return null;
                if (stats.TryGetProperty("success", out var ok) && ok.ValueKind == JsonValueKind.False) return null;
                var result = new Dictionary<string, DateTimeOffset?>();
                if (!stats.TryGetProperty("achievements", out var items) || items.ValueKind != JsonValueKind.Array) return result;
                foreach (var a in items.EnumerateArray())
                {
                    if (!a.TryGetProperty("apiname", out var n) || n.GetString() is not { Length: > 0 } name) continue;
                    if (!a.TryGetProperty("achieved", out var got) || !(got.ValueKind == JsonValueKind.Number && got.TryGetInt32(out var g) && g != 0 || got.ValueKind == JsonValueKind.True)) continue;
                    result[name] = a.TryGetProperty("unlocktime", out var t) && t.TryGetInt64(out var seconds) && seconds > 0 ? DateTimeOffset.FromUnixTimeSeconds(seconds) : null;
                }
                return result;
            }
            catch (JsonException) { return null; }
        }
    }

    /// <summary>One of an Epic game's achievements, as its definitions say (no player data).</summary>
    internal sealed record EpicDefinition(string Id, string Name, string Description, bool Hidden, string? IconUrl, string? LockedIconUrl);

    /// <summary>Epic's achievement answers (the launcher's GraphQL), read without trusting their shape.</summary>
    internal static class EpicAchievementData
    {
        /// <summary>
        /// The <c>locale</c> to ask Epic's achievement list in, for the language tag in use ("pt-BR" stays, "pt" becomes
        /// "pt-BR"). A tag with no region gets its usual one; Chinese is simplified or traditional by region and script.
        /// </summary>
        public static string Locale(string tag)
        {
            var t = (tag ?? "").Replace('_', '-').Trim();
            if (t.Length == 0) return "en-US";
            var parts = t.Split('-');
            string language = parts[0].ToLowerInvariant();
            string? region = parts.Skip(1).FirstOrDefault(p => p.Length == 2)?.ToUpperInvariant();
            bool traditional = parts.Any(p => p.Equals("Hant", StringComparison.OrdinalIgnoreCase)) || region is "TW" or "HK" or "MO";
            if (language == "zh") return traditional ? "zh-Hant" : "zh-CN";
            if (region != null) return language + "-" + region;
            return language switch
            {
                "en" => "en-US", "es" => "es-ES", "pt" => "pt-BR", "it" => "it-IT", "id" => "id-ID", "de" => "de-DE",
                "fr" => "fr-FR", "ja" => "ja-JP", "ko" => "ko-KR", "ru" => "ru-RU", "pl" => "pl-PL", "tr" => "tr-TR",
                "ar" => "ar", _ => language,
            };
        }

        /// <summary>
        /// A definitions answer. Ok is false when the answer can't be used (GraphQL errors, or not the expected shape): the
        /// caller then asks again in the plainer form. Ok with an empty list: the game has no achievements.
        /// </summary>
        public static (bool Ok, List<EpicDefinition> List) ParseDefinitions(string json)
        {
            try
            {
                using var doc = JsonDocument.Parse(json);
                var root = doc.RootElement;
                if (HasErrors(root)) return (false, new());
                if (!TryPath(root, out var record, "data", "Achievement", "productAchievementsRecordBySandbox")) return (false, new());
                var list = new List<EpicDefinition>();
                if (record.ValueKind != JsonValueKind.Object || !record.TryGetProperty("achievements", out var items) || items.ValueKind != JsonValueKind.Array) return (true, list);
                foreach (var item in items.EnumerateArray())
                {
                    if (!item.TryGetProperty("achievement", out var a) || a.ValueKind != JsonValueKind.Object) continue;
                    if (Str(a, "name") is not string id) continue;
                    list.Add(new EpicDefinition(id, Str(a, "unlockedDisplayName") ?? id, Str(a, "unlockedDescription") ?? "",
                        a.TryGetProperty("hidden", out var h) && h.ValueKind == JsonValueKind.True,
                        Url(Str(a, "unlockedIconLink")), Url(Str(a, "lockedIconLink"))));
                }
                return (true, list);
            }
            catch (JsonException) { return (false, new()); }
        }

        /// <summary>The player's unlocks in a sandbox (name → unlock date, when given), or null when the answer can't be used.</summary>
        public static Dictionary<string, DateTimeOffset?>? ParsePlayer(string json)
        {
            try
            {
                using var doc = JsonDocument.Parse(json);
                var root = doc.RootElement;
                if (HasErrors(root)) return null;
                if (!TryPath(root, out var records, "data", "PlayerAchievement", "playerAchievementGameRecordsBySandbox")) return null;
                var mine = new Dictionary<string, DateTimeOffset?>();
                if (records.ValueKind != JsonValueKind.Object || !records.TryGetProperty("records", out var recs) || recs.ValueKind != JsonValueKind.Array) return mine;
                foreach (var rec in recs.EnumerateArray())
                {
                    if (!rec.TryGetProperty("playerAchievements", out var list) || list.ValueKind != JsonValueKind.Array) continue;
                    foreach (var pa in list.EnumerateArray())
                    {
                        if (!pa.TryGetProperty("playerAchievement", out var a) || a.ValueKind != JsonValueKind.Object) continue;
                        if (!a.TryGetProperty("unlocked", out var u) || u.ValueKind != JsonValueKind.True || Str(a, "achievementName") is not string name) continue;
                        mine[name] = Str(a, "unlockDate") is string date && DateTimeOffset.TryParse(date, CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal, out var at) ? at : null;
                    }
                }
                return mine;
            }
            catch (JsonException) { return null; }
        }

        /// <summary>The definitions with the player's unlocks.</summary>
        public static List<Achievement> Combine(IEnumerable<EpicDefinition> definitions, IReadOnlyDictionary<string, DateTimeOffset?> unlocked) =>
            definitions.Select(d => new Achievement(d.Id, d.Name, d.Description, unlocked.ContainsKey(d.Id), unlocked.GetValueOrDefault(d.Id), d.Hidden,
                d.IconUrl, d.LockedIconUrl)).ToList();

        private static bool HasErrors(JsonElement root) =>
            root.ValueKind != JsonValueKind.Object
            || root.TryGetProperty("errors", out var errors) && errors.ValueKind == JsonValueKind.Array && errors.GetArrayLength() > 0;

        private static bool TryPath(JsonElement e, out JsonElement found, params string[] path)
        {
            found = e;
            foreach (var step in path)
                if (found.ValueKind != JsonValueKind.Object || !found.TryGetProperty(step, out found) || found.ValueKind == JsonValueKind.Null) return false;
            return true;
        }

        private static string? Str(JsonElement e, string name) =>
            e.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.String && v.GetString() is { Length: > 0 } s ? s : null;

        private static string? Url(string? s) => s != null && Uri.TryCreate(s, UriKind.Absolute, out var u) && u.Scheme is "https" or "http" ? s : null;
    }

    /// <summary>
    /// What Xbox Live said about an Xbox game's package (xbox-titles.json, by package family name). A package with no
    /// Xbox title, or one without achievements, is asked about again only after a week: a game can gain them in an update.
    /// </summary>
    internal sealed class XboxTitleLookup
    {
        /// <summary>The Xbox title's id, or null when Xbox Live knows no title for the package.</summary>
        public string? TitleId { get; set; }
        public bool HasAchievements { get; set; }
        public DateTimeOffset CheckedAt { get; set; }

        public static readonly TimeSpan AskAgainAfter = TimeSpan.FromDays(7);

        /// <summary>Whether the achievements service is worth asking about this title.</summary>
        public bool Usable => TitleId != null && HasAchievements;

        /// <summary>Whether to ask titlehub again: never for a usable title (a package's title doesn't change).</summary>
        public bool Stale(DateTimeOffset now) => !Usable && now - CheckedAt > AskAgainAfter;
    }

    /// <summary>
    /// Xbox Live's achievement answers (titlehub's title lookup and the achievements service, contract 2), read without
    /// trusting their shape. Modern titles only: Xbox 360 titles (contract 1) aren't read.
    /// </summary>
    internal static class XboxAchievementData
    {
        /// <summary>
        /// A titlehub answer for the packages <paramref name="asked"/>: what it says about each, by package family name.
        /// A package the answer doesn't name has no Xbox title. Null when the answer can't be used.
        /// </summary>
        public static Dictionary<string, XboxTitleLookup>? ParseTitles(string json, IReadOnlyList<string> asked, DateTimeOffset now)
        {
            try
            {
                using var doc = JsonDocument.Parse(json);
                if (doc.RootElement.ValueKind != JsonValueKind.Object || !doc.RootElement.TryGetProperty("titles", out var titles) || titles.ValueKind != JsonValueKind.Array) return null;
                var result = new Dictionary<string, XboxTitleLookup>(StringComparer.OrdinalIgnoreCase);
                foreach (var t in titles.EnumerateArray())
                {
                    if (t.ValueKind != JsonValueKind.Object || Id(t, "titleId") is not string titleId) continue;
                    // An answer for a single package that doesn't repeat its name is still about that package.
                    string? pfn = Str(t, "pfn") ?? (asked.Count == 1 && titles.GetArrayLength() == 1 ? asked[0] : null);
                    if (pfn == null || !asked.Contains(pfn, StringComparer.OrdinalIgnoreCase)) continue;
                    result[pfn] = new XboxTitleLookup { TitleId = titleId, HasAchievements = HasAchievements(t), CheckedAt = now };
                }
                foreach (var pfn in asked)
                    result.TryAdd(pfn, new XboxTitleLookup { CheckedAt = now });
                return result;
            }
            catch (JsonException) { return null; }
        }

        /// <summary>
        /// Whether a title has achievements to read. Not given: assumed so (the achievements service then decides). An
        /// Xbox 360 title (sourceVersion 1) has none Scarlett reads. A count of none is only believed with no gamerscore
        /// either, as titlehub may leave the count at 0 for a game not played yet.
        /// </summary>
        private static bool HasAchievements(JsonElement title)
        {
            if (!title.TryGetProperty("achievement", out var a) || a.ValueKind != JsonValueKind.Object) return true;
            if (Number(a, "sourceVersion") is double version && version < 2) return false;
            return !(Number(a, "totalAchievements") is 0 && Number(a, "totalGamerscore") is null or 0);
        }

        /// <summary>
        /// One page of the achievements service's answer, and the token for the next page (null: the last). Null when the
        /// answer can't be used.
        /// </summary>
        public static (List<Achievement> List, string? Continuation)? ParseAchievements(string json)
        {
            try
            {
                using var doc = JsonDocument.Parse(json);
                var root = doc.RootElement;
                if (root.ValueKind != JsonValueKind.Object || !root.TryGetProperty("achievements", out var items) || items.ValueKind != JsonValueKind.Array) return null;
                var list = new List<Achievement>();
                foreach (var item in items.EnumerateArray())
                    if (item.ValueKind == JsonValueKind.Object && FromItem(item) is Achievement a) list.Add(a);
                string? next = root.TryGetProperty("pagingInfo", out var paging) && paging.ValueKind == JsonValueKind.Object ? Str(paging, "continuationToken") : null;
                return (list, next);
            }
            catch (JsonException) { return null; }
        }

        /// <summary>
        /// An achievement: the locked text until it's unlocked (Xbox keeps both), the icon among its media, and progress
        /// only where its first requirement gives both numbers.
        /// </summary>
        private static Achievement? FromItem(JsonElement item)
        {
            if (Id(item, "id") is not string id) return null;
            bool unlocked = string.Equals(Str(item, "progressState"), "Achieved", StringComparison.OrdinalIgnoreCase);
            string unlockedText = Str(item, "description") ?? "", lockedText = Str(item, "lockedDescription") ?? "";
            string description = unlocked || lockedText.Length == 0 ? unlockedText : lockedText;
            bool hidden = item.TryGetProperty("isSecret", out var secret) && secret.ValueKind == JsonValueKind.True;

            DateTimeOffset? at = null;
            double? current = null, target = null;
            if (item.TryGetProperty("progression", out var progression) && progression.ValueKind == JsonValueKind.Object)
            {
                // "0001-01-01T00:00:00…" is Xbox's way of saying not unlocked.
                if (unlocked && Str(progression, "timeUnlocked") is string time
                    && DateTimeOffset.TryParse(time, CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal, out var t) && t.Year > 1) at = t;
                if (progression.TryGetProperty("requirements", out var reqs) && reqs.ValueKind == JsonValueKind.Array && reqs.GetArrayLength() > 0
                    && reqs[0].ValueKind == JsonValueKind.Object && Number(reqs[0], "current") is double c && Number(reqs[0], "target") is double max && max > 0)
                    (current, target) = (Math.Clamp(c, 0, max), max);
            }

            string? icon = null;
            if (item.TryGetProperty("mediaAssets", out var media) && media.ValueKind == JsonValueKind.Array)
                foreach (var m in media.EnumerateArray())
                    if (m.ValueKind == JsonValueKind.Object && string.Equals(Str(m, "type"), "Icon", StringComparison.OrdinalIgnoreCase) && Url(Str(m, "url")) is string url) { icon = url; break; }

            return new Achievement(id, Str(item, "name") ?? id, description, unlocked, at, hidden, icon, null, current, target);
        }

        /// <summary>An id Xbox may send as a string or a number.</summary>
        private static string? Id(JsonElement e, string name) =>
            !e.TryGetProperty(name, out var v) ? null
            : v.ValueKind == JsonValueKind.String ? (v.GetString() is { Length: > 0 } s ? s : null)
            : v.ValueKind == JsonValueKind.Number ? v.GetRawText() : null;

        /// <summary>A number Xbox may send as a number or as text ("12"); anything else is none.</summary>
        private static double? Number(JsonElement e, string name)
        {
            if (!e.TryGetProperty(name, out var v)) return null;
            if (v.ValueKind == JsonValueKind.Number && v.TryGetDouble(out var d) && double.IsFinite(d)) return d;
            if (v.ValueKind == JsonValueKind.String && double.TryParse(v.GetString(), NumberStyles.Float, CultureInfo.InvariantCulture, out var p) && double.IsFinite(p)) return p;
            return null;
        }

        private static string? Str(JsonElement e, string name) =>
            e.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.String && v.GetString() is { Length: > 0 } s ? s : null;

        private static string? Url(string? s) => s != null && Uri.TryCreate(s, UriKind.Absolute, out var u) && u.Scheme is "https" or "http" ? s : null;
    }

    // ── The record of unlocks ─────────────────────────────────────────

    /// <summary>
    /// Every unlock Scarlett has seen, kept for good (achievements.json): by store account ("steam:&lt;account id&gt;",
    /// "epic:&lt;Epic account id&gt;", "xbox:&lt;XUID&gt;"), then game ("steam:&lt;app id&gt;", "epic:&lt;AppName&gt;",
    /// "xbox:&lt;package family name&gt;"). Keyed by account so a second player's profile can sit beside the first.
    /// </summary>
    internal sealed class AchievementLedgerData
    {
        public Dictionary<string, AchievementLedgerAccount> Accounts { get; set; } = new();
    }

    internal sealed class AchievementLedgerAccount
    {
        public Dictionary<string, AchievementLedgerGame> Games { get; set; } = new();
        /// <summary>When the start-up import last read Steam's stats cache for this account: files older than that aren't read again.</summary>
        public DateTimeOffset? SteamImportedAt { get; set; }
    }

    internal sealed class AchievementLedgerGame
    {
        /// <summary>The game's name as last seen.</summary>
        public string Name { get; set; } = "";
        /// <summary>How many achievements the game had when last read (0: not known).</summary>
        public int Total { get; set; }
        /// <summary>By achievement id.</summary>
        public Dictionary<string, AchievementUnlock> Unlocks { get; set; } = new();
    }

    /// <summary>One unlock, as first seen. Never changed afterwards.</summary>
    internal sealed class AchievementUnlock
    {
        public string GameKey { get; set; } = "";
        public string GameName { get; set; } = "";
        public string Id { get; set; } = "";
        public string Name { get; set; } = "";
        public string Description { get; set; } = "";
        public string? IconUrl { get; set; }
        /// <summary>When the store says it was unlocked, if it says.</summary>
        public DateTimeOffset? UnlockedAt { get; set; }
        /// <summary>When Scarlett first saw it unlocked.</summary>
        public DateTimeOffset FirstSeenAt { get; set; }
        /// <summary><see cref="AchievementLedger.Import"/> (read from the store) or <see cref="AchievementLedger.Live"/> (seen while playing).</summary>
        public string Source { get; set; } = AchievementLedger.Import;

        /// <summary>When it happened as best known: the store's time, or when Scarlett saw it.</summary>
        public DateTimeOffset When => UnlockedAt ?? FirstSeenAt;
    }

    /// <summary>A game's line on the Achievements page.</summary>
    internal sealed record AchievementGameSummary(string Account, string GameKey, string Name, int Unlocked, int Total, DateTimeOffset? Latest);

    internal static class AchievementLedger
    {
        public const string Import = "import", Live = "live";

        /// <summary>
        /// Add the unlocked achievements of <paramref name="list"/> that aren't recorded yet; returns those. One already
        /// recorded is left exactly as it is, however it is seen again. Locked achievements are never stored, so a hidden
        /// one's real name is never written down before it is unlocked. <paramref name="changed"/>: whether anything in
        /// the record changed (the game's name or count too), so the file is only written when it did.
        /// </summary>
        public static List<AchievementUnlock> Merge(AchievementLedgerData data, string account, string gameKey, string gameName,
            IReadOnlyCollection<Achievement> list, string source, DateTimeOffset now, out bool changed)
        {
            changed = false;
            var added = new List<AchievementUnlock>();
            var unlocked = list.Where(a => a.Unlocked && a.Id.Length > 0).ToList();
            data.Accounts.TryGetValue(account, out var player);
            AchievementLedgerGame? game = null;
            player?.Games.TryGetValue(gameKey, out game);
            // A game with nothing unlocked yet isn't written down: the background import reads every Steam game's cache.
            if (game == null && unlocked.Count == 0) return added;
            if (player == null) data.Accounts[account] = player = new();
            if (game == null) { player.Games[gameKey] = game = new(); changed = true; }
            if (gameName.Length > 0 && game.Name != gameName) { game.Name = gameName; changed = true; }
            // The count only from a full list (a live unlock alone says nothing about the total).
            if (source == Import && list.Count > 0 && game.Total != list.Count) { game.Total = list.Count; changed = true; }
            foreach (var a in unlocked)
            {
                if (game.Unlocks.ContainsKey(a.Id)) continue;
                var record = new AchievementUnlock
                {
                    GameKey = gameKey, GameName = gameName.Length > 0 ? gameName : game.Name,
                    Id = a.Id, Name = a.Name, Description = a.Description, IconUrl = a.IconUrl,
                    UnlockedAt = a.UnlockedAt, FirstSeenAt = now, Source = source,
                };
                game.Unlocks[a.Id] = record;
                added.Add(record);
                changed = true;
            }
            return added;
        }

        /// <summary>The ids recorded as unlocked for a game.</summary>
        public static IEnumerable<string> UnlockedIds(AchievementLedgerData data, string account, string gameKey) =>
            data.Accounts.TryGetValue(account, out var player) && player.Games.TryGetValue(gameKey, out var game) ? game.Unlocks.Keys : Enumerable.Empty<string>();

        /// <summary>The newest unlocks first, from these accounts (all accounts when none is given).</summary>
        public static List<AchievementUnlock> Recent(AchievementLedgerData data, IReadOnlyCollection<string> accounts, int max) =>
            Players(data, accounts).SelectMany(p => p.Games.Values).SelectMany(g => g.Unlocks.Values)
                .OrderByDescending(u => u.When).ThenBy(u => u.Name, StringComparer.CurrentCultureIgnoreCase).Take(max).ToList();

        /// <summary>Every game with an unlock, the one played most recently (by its latest unlock) first.</summary>
        public static List<AchievementGameSummary> Games(AchievementLedgerData data, IReadOnlyCollection<string> accounts) =>
            data.Accounts.Where(a => accounts.Count == 0 || accounts.Contains(a.Key))
                .SelectMany(a => a.Value.Games.Select(g => new AchievementGameSummary(a.Key, g.Key, g.Value.Name, g.Value.Unlocks.Count,
                    Math.Max(g.Value.Total, g.Value.Unlocks.Count), g.Value.Unlocks.Count == 0 ? null : g.Value.Unlocks.Values.Max(u => u.When))))
                .Where(s => s.Unlocked > 0)
                .OrderByDescending(s => s.Latest).ThenBy(s => s.Name, StringComparer.CurrentCultureIgnoreCase).ToList();

        private static IEnumerable<AchievementLedgerAccount> Players(AchievementLedgerData data, IReadOnlyCollection<string> accounts) =>
            data.Accounts.Where(a => accounts.Count == 0 || accounts.Contains(a.Key)).Select(a => a.Value);
    }

    // ── Live unlocks ──────────────────────────────────────────────────

    internal static class LiveUnlocks
    {
        /// <summary>The store's clock and the PC's may differ a little, and a game may unlock one as it loads.</summary>
        public static readonly TimeSpan Slack = TimeSpan.FromMinutes(2);

        /// <summary>
        /// What was unlocked since the snapshot: unlocked now, not in <paramref name="known"/> (the snapshot taken when the
        /// session started, plus what has been seen since), and not unlocked before the session by the store's own time.
        /// That last rule keeps a cache that only fills in during the session (a first play) from counting old unlocks as new.
        /// </summary>
        public static List<Achievement> New(IReadOnlySet<string> known, IEnumerable<Achievement> now, DateTimeOffset sessionStarted) =>
            now.Where(a => a.Unlocked && a.Id.Length > 0 && !known.Contains(a.Id) && (a.UnlockedAt is not DateTimeOffset at || at >= sessionStarted - Slack)).ToList();

        /// <summary>
        /// The definitions with these unlocks added (from Steam's Web API, which may know of one before the stats file
        /// does). An achievement already unlocked keeps its own time.
        /// </summary>
        public static List<Achievement> WithUnlocks(IEnumerable<Achievement> definitions, IReadOnlyDictionary<string, DateTimeOffset?> unlocked) =>
            definitions.Select(a => !a.Unlocked && unlocked.TryGetValue(a.Id, out var at) ? a with { Unlocked = true, UnlockedAt = at } : a).ToList();
    }

    // ── Pop-ups ───────────────────────────────────────────────────────

    /// <summary>When Scarlett shows its own pop-up for an unlock, over the game.</summary>
    internal static class AchievementPopupRule
    {
        /// <summary>The setting's values, in the order Settings lists them. "auto": only when the store shows none.</summary>
        public const string Off = "off", Auto = "auto", Always = "always";
        public static readonly string[] Modes = { Off, Auto, Always };

        /// <summary>A saved value; anything unknown (or nothing) is the default.</summary>
        public static string ModeFor(string? saved) => saved is Off or Always ? saved : Auto;

        /// <summary>
        /// Whether the store shows its own pop-up for this session: Steam's overlay does for Steam games (and Steam
        /// shortcuts); the Epic launcher's overlay does for games it started, but not for those Legendary started; Xbox
        /// Game Bar does for Xbox games, however they were started.
        /// </summary>
        public static bool StoreShowsOwn(GameSource source, bool steamShortcut, bool viaLegendary) => source switch
        {
            GameSource.Steam => true,
            GameSource.Epic => !viaLegendary,
            GameSource.Xbox => true,
            _ => steamShortcut,
        };

        /// <summary>Whether to show Scarlett's pop-up. Never while time played and achievements are hidden.</summary>
        public static bool Show(string? saved, bool playStatsHidden, bool storeShowsOwn) => !playStatsHidden && ModeFor(saved) switch
        {
            Always => true,
            Auto => !storeShowsOwn,
            _ => false,
        };
    }
    /// <summary>
    /// How the pop-up looks and where it sits: Settings → Achievement pop-up style and position. Placement is worked
    /// out here in pixels so it can be tested; the pop-up window only applies it.
    /// </summary>
    internal static class AchievementPopupLook
    {
        public const string Capsule = "capsule", Card = "card", Chip = "chip", Tile = "tile";
        /// <summary>In the order Settings lists them. Capsule is the default.</summary>
        public static readonly string[] Styles = { Capsule, Card, Chip, Tile };

        public const string TopLeft = "top-left", Top = "top", TopRight = "top-right", BottomLeft = "bottom-left", Bottom = "bottom", BottomRight = "bottom-right";
        /// <summary>In the order Settings lists them. Bottom centre is the default.</summary>
        public static readonly string[] Positions = { TopLeft, Top, TopRight, BottomLeft, Bottom, BottomRight };

        public static string StyleFor(string? saved) => Array.IndexOf(Styles, saved) >= 0 ? saved! : Capsule;
        public static string PositionFor(string? saved) => Array.IndexOf(Positions, saved) >= 0 ? saved! : Bottom;

        public static bool AtTop(string position) => position is TopLeft or Top or TopRight;
        /// <summary>-1 left, 0 centre, 1 right.</summary>
        public static int Side(string position) => position switch { TopLeft or BottomLeft => -1, TopRight or BottomRight => 1, _ => 0 };

        /// <summary>
        /// The pop-up's top-left corner on a display (<paramref name="x"/>, <paramref name="y"/>, <paramref name="width"/> ×
        /// <paramref name="height"/>, pixels) for a pop-up <paramref name="w"/> × <paramref name="h"/>, kept
        /// <paramref name="edge"/> from the top or bottom and <paramref name="side"/> from the left or right.
        /// </summary>
        public static (int X, int Y) Place(string position, int x, int y, int width, int height, int w, int h, int edge, int side)
        {
            w = Math.Min(w, width);
            h = Math.Min(h, height);
            int left = Side(position) switch { -1 => x + side, 1 => x + width - w - side, _ => x + (width - w) / 2 };
            int top = AtTop(position) ? y + edge : y + height - h - edge;
            return (Math.Clamp(left, x, x + width - w), Math.Clamp(top, y, y + height - h));
        }
    }
}

