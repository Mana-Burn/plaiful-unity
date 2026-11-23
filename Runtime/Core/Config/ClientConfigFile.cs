using System.Collections.Generic;

namespace PlaifulSdk
{
    /// <summary>
    /// The client configuration file <c>plaiful init</c> (and <c>plaiful env</c>) writes in a Unity project, read by
    /// <see cref="ClientConfigParser.ParseConfigFile"/>. The editor imports it into <c>PlaifulConfig</c> whenever it
    /// changes. Dev comes from Plaiful (with the dev analytics ingest key for the product's editors); staging and prod
    /// from each environment's CDN copy once their CDN is known.
    /// </summary>
    public sealed class ClientConfigFile
    {
        /// <summary>The file's format, its <c>"format"</c> field.</summary>
        public const string Format = "plaiful-client-config/1";

        /// <summary>Where the CLI writes it, from the Unity project's folder.</summary>
        public const string DefaultPath = "Assets/Plaiful/plaiful-config.json";

        internal const string FormatFamily = "plaiful-client-config/";

        /// <summary>The product the file is for, or null.</summary>
        public string ProductId { get; set; }

        /// <summary>When the CLI wrote it (ISO 8601), or null.</summary>
        public string WrittenAt { get; set; }

        /// <summary>What wrote it, for example <c>plaiful 0.18.0</c>, or null.</summary>
        public string WrittenBy { get; set; }

        /// <summary>The environments in the file. One the file doesn't have is absent.</summary>
        public ParsedClientConfig Config { get; } = new ParsedClientConfig();

        /// <summary>Why the CLI couldn't write an environment, in its words.</summary>
        public Dictionary<PlaifulEnvironment, string> MissingNotes { get; } = new Dictionary<PlaifulEnvironment, string>();

        /// <summary>Why the file can't be read, or null when it can.</summary>
        public string Problem { get; set; }

        /// <summary>True when the file could be read.</summary>
        public bool Ok => Problem == null;
    }
}
