using System;
using System.Collections.Generic;
using System.Text;
using System.Text.RegularExpressions;

namespace PlaifulSdk
{
    /// <summary>
    /// What a records list asks for, and how it treats the network: query parameters the agent's route takes (such as
    /// <c>location_type</c>), and whether to read only the kept copy or to download again.
    /// </summary>
    /// <example>
    /// <code>
    /// var ruins = await Plaiful.Content.ListAsync("places", ContentQuery.Where("location_type", "RUIN"));
    /// var boot = await Plaiful.Content.ListAsync("monsters", new ContentQuery { CacheOnly = true });
    /// </code>
    /// </example>
    public sealed class ContentQuery
    {
        private static readonly Regex ParamName = new Regex("^[A-Za-z0-9_][A-Za-z0-9_.-]{0,63}$", RegexOptions.CultureInvariant);

        /// <summary>The query parameters, sent as given (URL-encoded). <c>limit</c> and <c>last_key</c> are the SDK's own (paging).</summary>
        public Dictionary<string, string> Params { get; set; } = new Dictionary<string, string>(StringComparer.Ordinal);

        /// <summary>Only the copy kept on this device; never the network. No copy is a <c>not_found</c> failure (server code <c>not_cached</c>).</summary>
        public bool CacheOnly { get; set; }

        /// <summary>Download again, unconditionally (the kept copy is still served when that fails).</summary>
        public bool Refresh { get; set; }

        /// <summary>A query with one parameter.</summary>
        public static ContentQuery Where(string name, string value)
        {
            return new ContentQuery().With(name, value);
        }

        /// <summary>Adds (or replaces) a parameter and returns this query.</summary>
        public ContentQuery With(string name, string value)
        {
            Params = Params ?? new Dictionary<string, string>(StringComparer.Ordinal);
            Params[name] = value;
            return this;
        }

        /// <summary>The read mode this query asks for.</summary>
        public CacheReadMode Mode => CacheOnly ? CacheReadMode.CacheOnly : Refresh ? CacheReadMode.Refresh : CacheReadMode.Default;

        /// <summary>
        /// The parameters as a query string (<c>a=1&amp;b=x%20y</c>), sorted by name so the same query always gives the
        /// same string. Empty when there are none.
        /// </summary>
        /// <exception cref="ArgumentException">A name isn't letters, digits, <c>_</c>, <c>.</c> and <c>-</c>; a name is
        /// <c>limit</c> or <c>last_key</c>; or a value is null or has control characters.</exception>
        public string ToQueryString()
        {
            if (Params == null || Params.Count == 0) return string.Empty;
            var names = new List<string>(Params.Keys);
            names.Sort(StringComparer.Ordinal);
            var sb = new StringBuilder();
            foreach (var name in names)
            {
                var value = Params[name];
                Check(name, value);
                if (sb.Length > 0) sb.Append('&');
                sb.Append(Uri.EscapeDataString(name)).Append('=').Append(Uri.EscapeDataString(value));
            }

            return sb.ToString();
        }

        private static void Check(string name, string value)
        {
            if (name == null || !ParamName.IsMatch(name))
            {
                throw new ArgumentException("'" + name + "' isn't a query parameter name (letters, digits, '_', '.' and '-').", nameof(Params));
            }

            if (name == "limit" || name == "last_key")
            {
                throw new ArgumentException("'" + name + "' is the SDK's own paging parameter: set ContentReaderOptions.PageSize instead.", nameof(Params));
            }

            if (value == null) throw new ArgumentException("The query parameter '" + name + "' has no value.", nameof(Params));
            foreach (var c in value)
            {
                if (char.IsControl(c)) throw new ArgumentException("The query parameter '" + name + "' has a control character.", nameof(Params));
            }
        }
    }
}
