namespace PlaifulSdk
{
    /// <summary>
    /// The version of the Plaiful client contract this SDK implements, sent with every call to the platform.
    /// </summary>
    public static class ContractVersion
    {
        /// <summary>The contract version this SDK implements.</summary>
        public const string Current = "0.1";

        /// <summary>The request header that carries <see cref="Current"/>.</summary>
        public const string HeaderName = "X-Plaiful-Contract";

        /// <summary>This SDK's own version (the UPM package version).</summary>
        public const string SdkVersion = "0.2.0";
    }
}
