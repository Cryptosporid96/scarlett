using System;
using System.Collections.Generic;

namespace Scarlett.Plugins
{
    /// <summary>
    /// The sites a plugin may reach (docs/plugins.md, "The package" and "Limits"): the manifest's <c>network</c> list,
    /// each a host name (<c>api.example.com</c>) or <c>*.</c> and a domain for its subdomains (<c>*.example.com</c>),
    /// and the check every <c>fetch</c> and every redirect passes: https, the default port, no user name or password in
    /// the address, a host name rather than an IP address, and a host the list names. No XAML: linked into the tests.
    /// </summary>
    internal static class PluginDomains
    {
        /// <summary>The most sites a manifest may list.</summary>
        public const int MaxDomains = 16;

        private const string Wildcard = "*.";

        /// <summary>Why a manifest's entry isn't a site Scarlett can check against, or null when it is one.</summary>
        public static string? Problem(string entry)
        {
            if (entry.Length == 0) return "A site can't be empty.";
            if (entry.Contains("://", StringComparison.Ordinal) || entry.Contains('/'))
                return "List the site's name only, such as \"api.example.com\": no https://, no path.";
            if (entry.Contains(':')) return "List the site's name only, without a port: plugins reach sites over https on its usual port.";
            string host = entry.StartsWith(Wildcard, StringComparison.Ordinal) ? entry[Wildcard.Length..] : entry;
            if (host.Length > 253) return "This name is longer than a site's name can be.";
            if (host.Contains('*')) return "A * may only start the name, as in \"*.example.com\", for every site under it.";
            foreach (char c in host)
                if (c is >= 'A' and <= 'Z') return "Write the site's name in lowercase.";
            var labels = host.Split('.');
            if (labels.Length < 2) return "A site needs a domain, such as \"example.com\". Plugins can't reach \"localhost\" or a name on the local network.";
            foreach (var label in labels)
            {
                if (label.Length is 0 or > 63) return "This isn't a site's name: each part between the dots has 1 to 63 characters.";
                if (label.StartsWith('-') || label.EndsWith('-')) return "This isn't a site's name: a part can't start or end with a hyphen.";
                foreach (char c in label)
                    if (c is not (>= 'a' and <= 'z' or >= '0' and <= '9' or '-'))
                        return "This isn't a site's name: use letters, digits, hyphens and dots (write other alphabets in their xn-- form).";
            }
            if (IsNumber(labels[^1])) return "Plugins reach sites by name, not by IP address.";
            if (host == "localhost" || host.EndsWith(".localhost", StringComparison.Ordinal) || host.EndsWith(".local", StringComparison.Ordinal))
                return "Plugins can't reach this device or the local network.";
            return null;
        }

        /// <summary>
        /// Why a plugin may not fetch <paramref name="url"/> with these sites listed, or null when it may. Every redirect is
        /// asked again.
        /// </summary>
        public static string? Refusal(IReadOnlyList<string> domains, string url)
        {
            if (!Uri.TryCreate(url, UriKind.Absolute, out var uri)) return "This isn't a web address.";
            return Refusal(domains, uri);
        }

        /// <inheritdoc cref="Refusal(IReadOnlyList{string}, string)"/>
        public static string? Refusal(IReadOnlyList<string> domains, Uri uri)
        {
            if (uri.Scheme != Uri.UriSchemeHttps) return "Plugins reach sites over https only.";
            if (uri.UserInfo.Length > 0) return "A web address can't carry a user name or password.";
            if (!uri.IsDefaultPort) return "Plugins reach sites on the usual https port only.";
            if (uri.HostNameType != UriHostNameType.Dns) return "Plugins reach sites by name, not by IP address.";
            string host = uri.IdnHost.TrimEnd('.').ToLowerInvariant();
            foreach (var entry in domains)
                if (Matches(entry, host)) return null;
            return $"{host} isn't one of the sites this plugin lists in its manifest.";
        }

        /// <summary>Whether a listed site covers a host: the same name, or for <c>*.domain</c>, a name under the domain.</summary>
        public static bool Matches(string entry, string host)
        {
            if (!entry.StartsWith(Wildcard, StringComparison.Ordinal)) return string.Equals(entry, host, StringComparison.Ordinal);
            string domain = entry[(Wildcard.Length - 1)..]; // ".example.com"
            return host.Length > domain.Length && host.EndsWith(domain, StringComparison.Ordinal);
        }

        private static bool IsNumber(string label)
        {
            foreach (char c in label)
                if (c is < '0' or > '9') return false;
            return true;
        }
    }
}
