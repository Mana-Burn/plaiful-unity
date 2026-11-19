using System;
using UnityEngine;

namespace PlaifulSdk
{
    /// <summary>
    /// The game's Plaiful settings for every environment, kept as an asset in a <c>Resources</c> folder
    /// (by default <c>Assets/Plaiful/Resources/PlaifulConfig.asset</c>). <b>Window › Plaiful</b> writes it from the
    /// product's client configuration. Every value in it is public: it ships in builds.
    /// </summary>
    /// <remarks>
    /// The build's environment is <see cref="SelectedEnvironment"/> (the editor's switcher), unless a scripting define
    /// overrides it: <c>PLAIFUL_ENV_PROD</c>, <c>PLAIFUL_ENV_STAGING</c> or <c>PLAIFUL_ENV_DEV</c>, which a CI build
    /// can set without touching the asset.
    /// </remarks>
    [CreateAssetMenu(fileName = "PlaifulConfig", menuName = "Plaiful/Config", order = 1000)]
    public sealed class PlaifulConfig : ScriptableObject
    {
        /// <summary>The name <see cref="Load"/> looks for in <c>Resources</c>.</summary>
        public const string ResourceName = "PlaifulConfig";

        /// <summary>Where the editor window creates the asset.</summary>
        public const string DefaultAssetPath = "Assets/Plaiful/Resources/PlaifulConfig.asset";

        [Tooltip("The environment this build talks to, unless a PLAIFUL_ENV_* scripting define overrides it.")]
        [SerializeField] private PlaifulEnvironment environment = PlaifulEnvironment.Dev;

        [SerializeField] private EnvironmentConfig dev = new EnvironmentConfig();
        [SerializeField] private EnvironmentConfig staging = new EnvironmentConfig();
        [SerializeField] private EnvironmentConfig prod = new EnvironmentConfig();

        [Tooltip("The Google OAuth Desktop client for linking Google accounts in the editor and desktop builds (one per game).")]
        [SerializeField] private GoogleSignInConfig googleSignIn = new GoogleSignInConfig();

        /// <summary>The game's Google OAuth Desktop client (the same in every environment; never null).</summary>
        public GoogleSignInConfig GoogleSignIn
        {
            get => googleSignIn ?? (googleSignIn = new GoogleSignInConfig());
            set => googleSignIn = value ?? new GoogleSignInConfig();
        }

        /// <summary>The environment chosen in the asset (the editor's switcher writes it).</summary>
        public PlaifulEnvironment SelectedEnvironment
        {
            get => environment;
            set => environment = value;
        }

        /// <summary>The environment from a <c>PLAIFUL_ENV_*</c> scripting define, or null when none is set.</summary>
        public static PlaifulEnvironment? EnvironmentFromDefines
        {
            get
            {
#if PLAIFUL_ENV_PROD
                return PlaifulEnvironment.Prod;
#elif PLAIFUL_ENV_STAGING
                return PlaifulEnvironment.Staging;
#elif PLAIFUL_ENV_DEV
                return PlaifulEnvironment.Dev;
#else
                return null;
#endif
            }
        }

        /// <summary>The environment this build talks to: a <c>PLAIFUL_ENV_*</c> define if set, else <see cref="SelectedEnvironment"/>.</summary>
        public PlaifulEnvironment BuildEnvironment => EnvironmentFromDefines ?? environment;

        /// <summary>The product id of the build's environment (the same product in every environment).</summary>
        public string ProductId => ConfigValues.Clean(Get(BuildEnvironment).productId)
            ?? ConfigValues.Clean(dev?.productId) ?? ConfigValues.Clean(staging?.productId) ?? ConfigValues.Clean(prod?.productId);

        /// <summary>The settings of one environment, as stored (never null).</summary>
        public EnvironmentConfig Get(PlaifulEnvironment env)
        {
            switch (env)
            {
                case PlaifulEnvironment.Staging: return staging ?? (staging = new EnvironmentConfig());
                case PlaifulEnvironment.Prod: return prod ?? (prod = new EnvironmentConfig());
                default: return dev ?? (dev = new EnvironmentConfig());
            }
        }

        /// <summary>Replaces one environment's settings.</summary>
        public void Set(PlaifulEnvironment env, EnvironmentConfig config)
        {
            if (config == null) throw new ArgumentNullException(nameof(config));
            switch (env)
            {
                case PlaifulEnvironment.Staging: staging = config; break;
                case PlaifulEnvironment.Prod: prod = config; break;
                default: dev = config; break;
            }
        }

        /// <summary>Loads the config from <c>Resources</c>, or returns null when the game has none yet.</summary>
        public static PlaifulConfig Load(string resourceName = ResourceName)
        {
            return Resources.Load<PlaifulConfig>(resourceName);
        }
    }
}
