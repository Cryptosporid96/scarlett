using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text;

namespace Scarlett.Services.Library
{
    /// <summary>A Steam account this PC remembers (an entry of Steam's config/loginusers.vdf).</summary>
    /// <param name="SteamId">The account's 64-bit Steam ID, the entry's key.</param>
    /// <param name="AccountName">The sign-in name (what Steam's AutoLoginUser holds).</param>
    /// <param name="PersonaName">The name friends see.</param>
    /// <param name="Remembered">Saved with Remember me: Steam can sign in to it without a password.</param>
    /// <param name="MostRecent">The account Steam signed in to last.</param>
    internal sealed record SteamAccount(string SteamId, string AccountName, string PersonaName, bool Remembered, bool MostRecent)
    {
        /// <summary>The name to show: the persona name, or the sign-in name when there is none.</summary>
        public string Shown => PersonaName.Length > 0 ? PersonaName : AccountName;

        /// <summary>The 32-bit account ID Steam keeps in ActiveProcess\ActiveUser while signed in to this account.</summary>
        public uint AccountId => SteamAccounts.AccountIdOf(SteamId);
    }

    /// <summary>
    /// What Steam's registry key (HKCU\Software\Valve\Steam) holds for signing in. An interface so the rules below can be
    /// tried without Steam; <see cref="SteamRegistry"/> is the real one.
    /// </summary>
    internal interface ISteamRegistry
    {
        /// <summary>The sign-in name Steam signs in to when it starts (AutoLoginUser).</summary>
        string? AutoLoginUser { get; set; }

        /// <summary>Steam's own Remember me switch for that sign-in (RememberPassword, a DWORD).</summary>
        int RememberPassword { get; set; }

        /// <summary>The account Steam is signed in to now (ActiveProcess\ActiveUser); 0 when none, or Steam is closed.</summary>
        uint ActiveUser { get; }
    }

    /// <summary>
    /// Switching the Steam account the way account switchers do it (TcNo Account Switcher's internal/steam, SteamFlow's
    /// AccountSwitcher, SteamAccountSwitcher2): with Steam closed, the chosen account becomes the one Steam signs in to
    /// (MostRecent and AutoLogin in loginusers.vdf, AutoLoginUser and RememberPassword in the registry). No password is read
    /// or kept: Steam signs in with the sign-in it saved for an account with Remember me, and for no other. The file and the
    /// registry are only read and written here; closing and starting Steam is <c>SteamAccountSwitch</c>.
    /// </summary>
    internal static class SteamAccounts
    {
        /// <summary>The first 64-bit Steam ID of an individual account; an account ID is the offset from it.</summary>
        private const ulong IndividualBase = 76561197960265728UL;

        internal static uint AccountIdOf(string steamId) =>
            ulong.TryParse(steamId, NumberStyles.None, CultureInfo.InvariantCulture, out var id) && id > IndividualBase && id - IndividualBase <= uint.MaxValue
                ? (uint)(id - IndividualBase)
                : 0;

        /// <summary>The accounts in loginusers.vdf's text, in the file's order. Entries without a sign-in name are left out.</summary>
        public static IReadOnlyList<SteamAccount> Parse(string loginUsers)
        {
            var users = Users(KeyValues.Parse(loginUsers));
            if (users == null) return Array.Empty<SteamAccount>();
            var accounts = new List<SteamAccount>();
            foreach (var (id, entry) in users.Children())
            {
                if (AccountIdOf(id) == 0) continue;
                var name = entry.Get("AccountName") ?? "";
                if (name.Length == 0) continue;
                accounts.Add(new SteamAccount(id, name, entry.Get("PersonaName") ?? "",
                    entry.Get("RememberPassword") == "1", entry.Get("MostRecent") == "1"));
            }
            return accounts;
        }

        /// <summary>
        /// loginusers.vdf's text with <paramref name="steamId"/> as the account Steam signs in to: MostRecent and AutoLogin
        /// "1" for it and "0" for the others, AllowAutoLogin "1" for it where the file has the key (older Steam builds).
        /// Everything else stays as it was, the others' Remember me included, so switching back works too. Null when the
        /// file has no such account.
        /// </summary>
        public static string? SignInAs(string loginUsers, string steamId)
        {
            var root = KeyValues.Parse(loginUsers);
            var users = Users(root);
            if (users?.Child(steamId) == null) return null;
            foreach (var (id, entry) in users.Children())
            {
                bool target = id == steamId;
                entry.Set("MostRecent", target ? "1" : "0", add: target);
                entry.Set("AutoLogin", target ? "1" : "0", add: target);
                if (target) entry.Set("AllowAutoLogin", "1", add: false);
            }
            return root.ToText();
        }

        /// <summary>
        /// The account Steam is signed in to, or will sign in to when it starts: the one signed in now (while Steam runs),
        /// else the one AutoLoginUser names, else the most recent.
        /// </summary>
        public static SteamAccount? Current(IReadOnlyList<SteamAccount> accounts, uint activeUser, string? autoLoginUser)
        {
            if (activeUser != 0) return accounts.FirstOrDefault(a => a.AccountId == activeUser);
            if (!string.IsNullOrEmpty(autoLoginUser)
                && accounts.FirstOrDefault(a => string.Equals(a.AccountName, autoLoginUser, StringComparison.OrdinalIgnoreCase)) is { } named)
                return named;
            return accounts.FirstOrDefault(a => a.MostRecent);
        }

        /// <summary>Steam's registry half of the switch: it signs in to <paramref name="account"/> when it starts.</summary>
        public static void PointRegistryAt(ISteamRegistry registry, SteamAccount account)
        {
            registry.AutoLoginUser = account.AccountName;
            registry.RememberPassword = 1;
        }

        /// <summary>Steam is signed in to <paramref name="account"/> now.</summary>
        public static bool SignedInAs(ISteamRegistry registry, SteamAccount account) =>
            account.AccountId != 0 && registry.ActiveUser == account.AccountId;

        private static KeyValues? Users(KeyValues root) => root.Child("users");

        /// <summary>
        /// Valve's KeyValues text kept in its order, so loginusers.vdf can be written back with only the changed values
        /// changed (<c>VdfNode</c> reads, but forgets the order).
        /// </summary>
        private sealed class KeyValues
        {
            private readonly List<(string Key, string? Value, KeyValues? Child)> _items = new();

            public string? Get(string key) =>
                _items.FirstOrDefault(i => i.Child == null && string.Equals(i.Key, key, StringComparison.OrdinalIgnoreCase)).Value;

            public KeyValues? Child(string key) =>
                _items.FirstOrDefault(i => i.Child != null && string.Equals(i.Key, key, StringComparison.OrdinalIgnoreCase)).Child;

            public IEnumerable<(string Key, KeyValues Child)> Children() =>
                _items.Where(i => i.Child != null).Select(i => (i.Key, i.Child!));

            public void Set(string key, string value, bool add)
            {
                int index = _items.FindIndex(i => i.Child == null && string.Equals(i.Key, key, StringComparison.OrdinalIgnoreCase));
                if (index >= 0) _items[index] = (_items[index].Key, value, null);
                else if (add) _items.Add((key, value, null));
            }

            public static KeyValues Parse(string text)
            {
                int i = 0;
                var root = new KeyValues();
                root.Read(text, ref i);
                return root;
            }

            private void Read(string s, ref int i)
            {
                while (Token(s, ref i) is { } key && key != "}")
                {
                    SkipSpace(s, ref i);
                    if (i < s.Length && s[i] == '{')
                    {
                        i++;
                        var child = new KeyValues();
                        child.Read(s, ref i);
                        _items.Add((key, null, child));
                    }
                    else if (Token(s, ref i) is { } value) _items.Add((key, value, null));
                    else return;
                }
            }

            public string ToText()
            {
                var text = new StringBuilder();
                Write(text, 0);
                return text.ToString();
            }

            // Steam's own layout: tabs, a key and its value two tabs apart, braces on their own lines.
            private void Write(StringBuilder text, int depth)
            {
                var indent = new string('\t', depth);
                foreach (var (key, value, child) in _items)
                {
                    if (child != null)
                    {
                        text.Append(indent).Append(Quote(key)).Append('\n');
                        text.Append(indent).Append("{\n");
                        child.Write(text, depth + 1);
                        text.Append(indent).Append("}\n");
                    }
                    else text.Append(indent).Append(Quote(key)).Append("\t\t").Append(Quote(value!)).Append('\n');
                }
            }

            private static string Quote(string value) => '"' + value.Replace("\\", "\\\\").Replace("\"", "\\\"") + '"';

            private static void SkipSpace(string s, ref int i)
            {
                while (i < s.Length)
                {
                    if (char.IsWhiteSpace(s[i])) i++;
                    else if (s[i] == '/' && i + 1 < s.Length && s[i + 1] == '/') { while (i < s.Length && s[i] != '\n') i++; }
                    else break;
                }
            }

            private static string? Token(string s, ref int i)
            {
                SkipSpace(s, ref i);
                if (i >= s.Length) return null;
                if (s[i] == '}') { i++; return "}"; }
                if (s[i] == '"')
                {
                    i++;
                    var token = new StringBuilder();
                    while (i < s.Length && s[i] != '"')
                    {
                        if (s[i] == '\\' && i + 1 < s.Length)
                        {
                            char next = s[i + 1];
                            token.Append(next switch { 'n' => '\n', 't' => '\t', _ => next });
                            i += 2;
                            continue;
                        }
                        token.Append(s[i++]);
                    }
                    i++; // the closing quote
                    return token.ToString();
                }
                int start = i;
                while (i < s.Length && !char.IsWhiteSpace(s[i]) && s[i] != '{' && s[i] != '}') i++;
                return s[start..i];
            }
        }
    }

    /// <summary>Steam's registry key for the current Windows user.</summary>
    internal sealed class SteamRegistry : ISteamRegistry
    {
        private const string Key = @"Software\Valve\Steam";

        public string? AutoLoginUser
        {
            get => Read(Key, "AutoLoginUser") as string;
            set
            {
                using var key = Microsoft.Win32.Registry.CurrentUser.CreateSubKey(Key);
                key.SetValue("AutoLoginUser", value ?? "", Microsoft.Win32.RegistryValueKind.String);
            }
        }

        public int RememberPassword
        {
            get => Read(Key, "RememberPassword") is int value ? value : 0;
            set
            {
                using var key = Microsoft.Win32.Registry.CurrentUser.CreateSubKey(Key);
                key.SetValue("RememberPassword", value, Microsoft.Win32.RegistryValueKind.DWord);
            }
        }

        public uint ActiveUser => Read(Key + @"\ActiveProcess", "ActiveUser") is int value ? unchecked((uint)value) : 0;

        private static object? Read(string path, string name)
        {
            try
            {
                using var key = Microsoft.Win32.Registry.CurrentUser.OpenSubKey(path);
                return key?.GetValue(name);
            }
            catch (Exception ex) when (ex is System.Security.SecurityException or UnauthorizedAccessException or System.IO.IOException) { return null; }
        }
    }
}
