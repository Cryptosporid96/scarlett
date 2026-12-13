using Scarlett.HostApi;
using Scarlett.Models;
using System;
using System.Collections.Generic;
using System.IO;
using System.Text;
using System.Text.Json;

namespace Scarlett.Plugins
{
    /// <summary>
    /// The library as plugins read it (docs/plugins.md, "Reading the library"): a snapshot made once per change and handed
    /// to every plugin that asks, on any thread. Nothing is made until a plugin asks (with no plugin on, nothing here
    /// runs), and what was made is kept while the version (the library's list and the time played) stays the same. The
    /// snapshot finds a game by its GameInfo ID, for the shelves and collections; its JSON, for
    /// <c>scarlett.library.games()</c>, is made the first time a plugin reads it. No XAML: linked into the tests.
    /// </summary>
    internal sealed class PluginLibrary
    {
        private readonly Func<IReadOnlyList<Game>> _games;
        private readonly Func<Game, long?> _secondsPlayed;
        private readonly Func<object?> _version;
        private readonly object _gate = new();
        // Each game's GameInfo ID by its key, kept across snapshots: a key's ID never changes, and making one is a hash.
        private readonly Dictionary<string, string> _ids = new(StringComparer.Ordinal);
        private PluginLibrarySnapshot? _snapshot;
        private object? _madeFrom;

        /// <param name="games">Every game in the library (not the apps), hidden ones too.</param>
        /// <param name="secondsPlayed">A game's time played, as Scarlett records it.</param>
        /// <param name="version">What the snapshot is made from, compared with <see cref="object.Equals(object, object)"/>.</param>
        public PluginLibrary(Func<IReadOnlyList<Game>> games, Func<Game, long?> secondsPlayed, Func<object?> version)
        {
            _games = games;
            _secondsPlayed = secondsPlayed;
            _version = version;
        }

        /// <summary>The library now: the snapshot kept, or a new one when the library or the time played changed.</summary>
        public PluginLibrarySnapshot Current()
        {
            lock (_gate)
            {
                var now = _version();
                if (_snapshot != null && Equals(now, _madeFrom)) return _snapshot;
                var games = _games();
                // Keys that left the library long ago aren't kept for ever.
                if (_ids.Count > games.Count * 4 + 256) _ids.Clear();
                var byId = new Dictionary<string, Game>(games.Count, StringComparer.Ordinal);
                foreach (var game in games)
                {
                    if (!_ids.TryGetValue(game.Key, out var id)) _ids[game.Key] = id = GameInfo.IdFor(game.Key);
                    byId.TryAdd(id, game);
                }
                _madeFrom = now;
                return _snapshot = new PluginLibrarySnapshot(games, byId, _secondsPlayed);
            }
        }
    }

    /// <summary>The library at one moment, as <see cref="PluginLibrary"/> made it. Safe to read from any thread.</summary>
    internal sealed class PluginLibrarySnapshot
    {
        private readonly IReadOnlyList<Game> _games;
        private readonly Dictionary<string, Game> _byId;
        private readonly Func<Game, long?> _secondsPlayed;
        private readonly object _gate = new();
        private string? _json;

        internal PluginLibrarySnapshot(IReadOnlyList<Game> games, Dictionary<string, Game> byId, Func<Game, long?> secondsPlayed)
        {
            _games = games;
            _byId = byId;
            _secondsPlayed = secondsPlayed;
        }

        public int Count => _byId.Count;

        /// <summary>Whether a game with this GameInfo ID is in the library.</summary>
        public bool Has(string id) => _byId.ContainsKey(id);

        /// <summary>
        /// The games with these IDs, in their order: an ID no game has is left out, and so is a game
        /// <paramref name="leaveOut"/> says to (a hidden one). None for null (no list yet).
        /// </summary>
        public IReadOnlyList<Game> Resolve(IReadOnlyList<string>? ids, Func<Game, bool>? leaveOut = null)
        {
            if (ids == null || ids.Count == 0) return Array.Empty<Game>();
            var games = new List<Game>(ids.Count);
            foreach (var id in ids)
                if (_byId.TryGetValue(id, out var game) && leaveOut?.Invoke(game) != true) games.Add(game);
            return games;
        }

        /// <summary>Every game as GameInfo, a JSON array in the library's order: made the first time it is asked for, then kept.</summary>
        public string Json
        {
            get
            {
                lock (_gate)
                {
                    if (_json != null) return _json;
                    using var output = new MemoryStream();
                    using (var writer = new Utf8JsonWriter(output))
                    {
                        writer.WriteStartArray();
                        foreach (var game in _games) PluginGameJson.Write(writer, GameInfo.From(game, _secondsPlayed(game)));
                        writer.WriteEndArray();
                    }
                    return _json = Encoding.UTF8.GetString(output.ToArray());
                }
            }
        }

        /// <summary>One game as GameInfo JSON, or null when no game has this ID.</summary>
        public string? JsonOf(string id) =>
            _byId.TryGetValue(id, out var game) ? PluginGameJson.Info(GameInfo.From(game, _secondsPlayed(game))) : null;
    }

    /// <summary>GameInfo as a plugin sees it, in JSON (docs/plugins.md): <c>{ id, title, source, installed, lastPlayed, playtime, played, artwork }</c>.</summary>
    internal static class PluginGameJson
    {
        public static void Write(Utf8JsonWriter writer, GameInfo game)
        {
            writer.WriteStartObject();
            writer.WriteString("id", game.Id);
            writer.WriteString("title", game.Title);
            writer.WriteString("source", game.Source);
            writer.WriteBoolean("installed", game.Installed);
            if (game.LastPlayed is { } at) writer.WriteString("lastPlayed", at.ToUniversalTime().ToString("o"));
            else writer.WriteNull("lastPlayed");
            if (game.Playtime is { } time) writer.WriteNumber("playtime", (long)time.TotalSeconds);
            else writer.WriteNull("playtime");
            writer.WriteBoolean("played", game.Played);
            writer.WriteStartObject("artwork");
            writer.WriteString("cover", game.Artwork.Cover);
            writer.WriteString("landscape", game.Artwork.Landscape);
            writer.WriteString("hero", game.Artwork.Hero);
            writer.WriteString("logo", game.Artwork.Logo);
            writer.WriteEndObject();
            writer.WriteEndObject();
        }

        /// <summary>The game alone.</summary>
        public static string Info(GameInfo game) => Make(writer => Write(writer, game));

        /// <summary>A game event's payload: <c>{ game }</c>.</summary>
        public static string Payload(GameInfo game) => Make(writer =>
        {
            writer.WriteStartObject();
            writer.WritePropertyName("game");
            Write(writer, game);
            writer.WriteEndObject();
        });

        private static string Make(Action<Utf8JsonWriter> write)
        {
            using var output = new MemoryStream();
            using (var writer = new Utf8JsonWriter(output)) write(writer);
            return Encoding.UTF8.GetString(output.ToArray());
        }
    }
}
