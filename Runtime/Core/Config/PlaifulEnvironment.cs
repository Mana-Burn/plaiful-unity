using System;
using System.Collections.Generic;

namespace PlaifulSdk
{
    /// <summary>The Plaiful environments a product is provisioned in.</summary>
    public enum PlaifulEnvironment
    {
        /// <summary>Development: where a studio builds and tests.</summary>
        Dev = 0,

        /// <summary>Staging: the release candidate.</summary>
        Staging = 1,

        /// <summary>Production: real players.</summary>
        Prod = 2,
    }

    /// <summary>Helpers for <see cref="PlaifulEnvironment"/>.</summary>
    public static class PlaifulEnvironments
    {
        /// <summary>Every environment, in promotion order.</summary>
        public static readonly IReadOnlyList<PlaifulEnvironment> All =
            new[] { PlaifulEnvironment.Dev, PlaifulEnvironment.Staging, PlaifulEnvironment.Prod };

        /// <summary>The platform's id for an environment: <c>dev</c>, <c>staging</c> or <c>prod</c>.</summary>
        public static string ToId(this PlaifulEnvironment environment)
        {
            switch (environment)
            {
                case PlaifulEnvironment.Staging: return "staging";
                case PlaifulEnvironment.Prod: return "prod";
                default: return "dev";
            }
        }

        /// <summary>Parses <c>dev</c>, <c>staging</c> or <c>prod</c> (also <c>development</c> and <c>production</c>).</summary>
        public static bool TryParse(string value, out PlaifulEnvironment environment)
        {
            environment = PlaifulEnvironment.Dev;
            if (value == null) return false;
            switch (value.Trim().ToLowerInvariant())
            {
                case "dev":
                case "development":
                    environment = PlaifulEnvironment.Dev;
                    return true;
                case "staging":
                    environment = PlaifulEnvironment.Staging;
                    return true;
                case "prod":
                case "production":
                    environment = PlaifulEnvironment.Prod;
                    return true;
                default:
                    return false;
            }
        }

        /// <summary>Parses an environment id, or returns null when it isn't one.</summary>
        public static PlaifulEnvironment? Parse(string value)
        {
            return TryParse(value, out var env) ? env : (PlaifulEnvironment?)null;
        }
    }

    /// <summary>Optional platform services a game can say it uses; their settings then count as required.</summary>
    [Flags]
    public enum PlaifulServices
    {
        /// <summary>Records and assets only (always required).</summary>
        None = 0,

        /// <summary>OVID's REST API (<c>ovidApiUrl</c>).</summary>
        Ovid = 1,

        /// <summary>The live socket (<c>prismWsUrl</c>).</summary>
        Live = 2,

        /// <summary>Analytics ingest (<c>analyticsIngestUrl</c> and <c>analyticsIngestKey</c>).</summary>
        Analytics = 4,
    }
}
