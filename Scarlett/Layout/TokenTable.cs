using System;
using System.Collections.Generic;

namespace Scarlett.Layout
{
    /// <summary>
    /// A table of tokens a theme can set, each read and written through its static property, with the values they had
    /// before any theme set one (the compiled values), taken when the table is made. A live rebuild puts the compiled
    /// values back before it applies the next theme's, so nothing a previous theme set lingers. A derived token (one whose
    /// compiled value is worked out from others, such as the focus ring's radius from the corner radius and the ring's
    /// gap) isn't put back as a number: that would fix it at the value it had at start, and a theme that changes what it is
    /// worked out from would no longer move it. It is told to work its value out again instead. Free of XAML.
    /// </summary>
    internal sealed class TokenTable<T>
    {
        private readonly IReadOnlyDictionary<string, (Func<T> Get, Action<T> Set)> _tokens;
        private readonly Dictionary<string, T> _compiled = new(StringComparer.Ordinal);
        private readonly IReadOnlyDictionary<string, Func<bool>> _derived;

        /// <param name="tokens">Each token's getter and setter, by name.</param>
        /// <param name="include">Whether a token is put back by <see cref="ResetToCompiled"/> (the ones another owner applies aren't).</param>
        /// <param name="derived">
        /// The derived tokens, each with what makes it work its value out again (true when that changed its value).
        /// </param>
        public TokenTable(IReadOnlyDictionary<string, (Func<T> Get, Action<T> Set)> tokens, Func<string, bool> include,
            IReadOnlyDictionary<string, Func<bool>>? derived = null)
        {
            _tokens = tokens;
            _derived = derived ?? new Dictionary<string, Func<bool>>();
            foreach (var (name, token) in tokens)
                if (include(name) && !_derived.ContainsKey(name)) _compiled[name] = token.Get();
        }

        /// <summary>
        /// Gives a token a value; false when there is no such token or it already had the value. A derived token always
        /// keeps the value given, even one equal to what it is worked out as at that moment: a theme that gives the focus
        /// ring 11 before its own corner radius of 12 asked for 11, not for the ring to follow the corners to 15.
        /// </summary>
        public bool Set(string name, T value)
        {
            if (!_tokens.TryGetValue(name, out var token)) return false;
            bool same = EqualityComparer<T>.Default.Equals(token.Get(), value);
            if (same && !_derived.ContainsKey(name)) return false;
            token.Set(value);
            return !same;
        }

        /// <summary>Puts every compiled value back, and has every derived token work its value out again. Returns how many changed.</summary>
        public int ResetToCompiled()
        {
            int changed = 0;
            foreach (var (name, value) in _compiled)
                if (Set(name, value)) changed++;
            foreach (var derive in _derived.Values)
                if (derive()) changed++;
            return changed;
        }
    }
}
