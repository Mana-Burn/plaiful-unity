using System;
using System.Collections.Generic;
using System.Globalization;

namespace PlaifulSdk
{
    /// <summary>
    /// The version of the Plaiful client contract this SDK implements, sent with every call to the platform, and the
    /// check of the version the server answers with (<see cref="HeaderName"/> on HTTP replies, <c>contract</c> on a
    /// character's <c>complete</c> frame).
    /// </summary>
    /// <remarks>
    /// The rule (game-client-integration.md, "Contract version"): a minor release only adds, so a client on an older
    /// minor of the same major keeps working; a breaking change is a new major, and the old one is then listed in
    /// <see cref="DeprecatedHeaderName"/> and keeps working for two more minor releases. The SDK warns once when the
    /// server's major is ahead of its own or its own version is deprecated; it never fails a call for it.
    /// </remarks>
    public static class ContractVersion
    {
        /// <summary>The contract version this SDK implements.</summary>
        public const string Current = "0.1";

        /// <summary>The header that carries the version: sent with each request, and on each game response.</summary>
        public const string HeaderName = "X-Plaiful-Contract";

        /// <summary>The response header listing the versions the server has deprecated (comma separated).</summary>
        public const string DeprecatedHeaderName = "X-Plaiful-Contract-Deprecated";

        /// <summary>This SDK's own version (the UPM package version).</summary>
        public const string SdkVersion = "0.11.0-beta.2";

        /// <summary>The watch every <see cref="ApiClient"/> and the live socket report to unless given their own.</summary>
        public static ContractWatch Shared { get; } = new ContractWatch();

        /// <summary>Reads <c>major.minor</c>. False for anything else.</summary>
        public static bool TryParse(string version, out int major, out int minor)
        {
            major = 0;
            minor = 0;
            if (string.IsNullOrWhiteSpace(version)) return false;
            var parts = version.Trim().Split('.');
            return parts.Length == 2
                && int.TryParse(parts[0], NumberStyles.None, CultureInfo.InvariantCulture, out major)
                && int.TryParse(parts[1], NumberStyles.None, CultureInfo.InvariantCulture, out minor);
        }

        /// <summary>
        /// Compares the server's version (and its deprecated list) with <paramref name="client"/>. Pure: logs nothing.
        /// </summary>
        /// <param name="server">The server's <see cref="HeaderName"/>; null or malformed gives <see cref="ContractStatus.Unknown"/>.</param>
        /// <param name="deprecated">The server's <see cref="DeprecatedHeaderName"/>, or null.</param>
        /// <param name="client">The client's version; <see cref="Current"/> by default.</param>
        public static ContractCheck Check(string server, string deprecated = null, string client = Current)
        {
            var list = ParseList(deprecated);
            var status = ContractStatus.Unknown;
            if (list.Contains(client)) status = ContractStatus.Deprecated;
            else if (TryParse(server, out var sMajor, out var sMinor) && TryParse(client, out var cMajor, out var cMinor))
            {
                if (sMajor > cMajor) status = ContractStatus.MajorAhead;
                else if (sMajor < cMajor) status = ContractStatus.ServerOlder;
                else if (sMinor > cMinor) status = ContractStatus.ServerNewer;
                else if (sMinor < cMinor) status = ContractStatus.ServerOlder;
                else status = ContractStatus.Current;
            }

            return new ContractCheck(client, server?.Trim(), list, status);
        }

        private static List<string> ParseList(string header)
        {
            var list = new List<string>();
            if (string.IsNullOrWhiteSpace(header)) return list;
            foreach (var p in header.Split(','))
            {
                var v = p.Trim();
                if (TryParse(v, out _, out _) && !list.Contains(v)) list.Add(v);
            }

            return list;
        }
    }

    /// <summary>How the server's contract version compares with the client's.</summary>
    public enum ContractStatus
    {
        /// <summary>The server didn't say (an older server, a CDN file, a browser that can't read the header).</summary>
        Unknown,

        /// <summary>The same version.</summary>
        Current,

        /// <summary>A newer minor of the same major: only additions, nothing to do.</summary>
        ServerNewer,

        /// <summary>The server is older than the client (a newer SDK against an older server).</summary>
        ServerOlder,

        /// <summary>The server speaks a newer major: update the SDK (warned once).</summary>
        MajorAhead,

        /// <summary>The server lists the client's version as deprecated: update the SDK (warned once).</summary>
        Deprecated,
    }

    /// <summary>One comparison of the server's contract version with the client's.</summary>
    public sealed class ContractCheck
    {
        internal ContractCheck(string client, string server, IReadOnlyList<string> deprecated, ContractStatus status)
        {
            Client = client;
            Server = string.IsNullOrEmpty(server) ? null : server;
            DeprecatedVersions = deprecated;
            Status = status;
        }

        /// <summary>The client's version.</summary>
        public string Client { get; }

        /// <summary>The server's version, or null when it didn't say.</summary>
        public string Server { get; }

        /// <summary>The versions the server has deprecated (empty when none).</summary>
        public IReadOnlyList<string> DeprecatedVersions { get; }

        /// <summary>How the two compare.</summary>
        public ContractStatus Status { get; }

        /// <summary>True when the developer should update the SDK.</summary>
        public bool NeedsUpdate => Status == ContractStatus.MajorAhead || Status == ContractStatus.Deprecated;

        /// <summary>What to tell the developer, or null when there's nothing to say.</summary>
        public string Message
        {
            get
            {
                switch (Status)
                {
                    case ContractStatus.MajorAhead:
                        return "The Plaiful server speaks contract " + Server + ", a newer major than this SDK's " + Client +
                            " (SDK " + ContractVersion.SdkVersion + "). This build keeps working while " + Client + " is supported: update the SDK.";
                    case ContractStatus.Deprecated:
                        return "The Plaiful server has deprecated contract " + Client + ", which this SDK (" + ContractVersion.SdkVersion +
                            ") speaks. It keeps working for two more minor releases: update the SDK.";
                    default:
                        return null;
                }
            }
        }
    }

    /// <summary>
    /// Watches the contract versions the server answers with: keeps the last one (<see cref="Last"/>) and warns once per
    /// status (a newer major, a deprecated version) through <see cref="PlaifulLog"/>, or the callback given.
    /// </summary>
    public sealed class ContractWatch
    {
        private readonly object _lock = new object();
        private readonly HashSet<ContractStatus> _warned = new HashSet<ContractStatus>();
        private readonly Action<string> _warn;
        private readonly string _client;

        /// <summary>Creates a watch.</summary>
        /// <param name="warn">Where the warning goes; <see cref="PlaifulLog.Warning"/> by default.</param>
        /// <param name="client">The client's version; <see cref="ContractVersion.Current"/> by default.</param>
        public ContractWatch(Action<string> warn = null, string client = ContractVersion.Current)
        {
            _warn = warn ?? PlaifulLog.Warning;
            _client = client;
        }

        /// <summary>The last version the server said (null until one did).</summary>
        public ContractCheck Last { get; private set; }

        /// <summary>How many warnings this watch has given.</summary>
        public int Warnings { get; private set; }

        /// <summary>Raised once per warning (after it's logged).</summary>
        public event Action<ContractCheck> Warned;

        /// <summary>
        /// Reads one answer's versions. An answer that names none changes nothing. Returns the check, or null when the
        /// server didn't say.
        /// </summary>
        public ContractCheck Observe(string server, string deprecated = null)
        {
            if (string.IsNullOrWhiteSpace(server) && string.IsNullOrWhiteSpace(deprecated)) return null;
            var check = ContractVersion.Check(server, deprecated, _client);
            var warn = false;
            lock (_lock)
            {
                Last = check;
                if (check.NeedsUpdate && _warned.Add(check.Status))
                {
                    Warnings++;
                    warn = true;
                }
            }

            if (warn)
            {
                try
                {
                    _warn(check.Message);
                }
                catch
                {
                    // A broken logger must never break a call.
                }

                try
                {
                    Warned?.Invoke(check);
                }
                catch
                {
                    // Nor a broken handler.
                }
            }

            return check;
        }

        /// <summary>Reads a response's <see cref="ContractVersion.HeaderName"/> and <see cref="ContractVersion.DeprecatedHeaderName"/>.</summary>
        public ContractCheck Observe(HttpResponse response)
        {
            if (response == null || response.IsTransportFailure) return null;
            return Observe(response.GetHeader(ContractVersion.HeaderName), response.GetHeader(ContractVersion.DeprecatedHeaderName));
        }
    }
}
