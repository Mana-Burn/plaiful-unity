using UnityEngine;

namespace PlaifulSdk
{
    /// <summary>Points <see cref="PlaifulLog"/> at the Unity console.</summary>
    public static class UnityPlaifulLog
    {
        /// <summary>Sends the SDK's log lines to <c>Debug.Log</c>, <c>Debug.LogWarning</c> and <c>Debug.LogError</c>.</summary>
        public static void Install()
        {
            PlaifulLog.Sink = Write;
        }

        private static void Write(PlaifulLogLevel level, string message)
        {
            switch (level)
            {
                case PlaifulLogLevel.Error:
                    Debug.LogError(message);
                    break;
                case PlaifulLogLevel.Warning:
                    Debug.LogWarning(message);
                    break;
                default:
                    Debug.Log(message);
                    break;
            }
        }

        [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.SubsystemRegistration)]
        private static void InstallForPlayer()
        {
            if (PlaifulLog.Sink == null) Install();
        }

#if UNITY_EDITOR
        [UnityEditor.InitializeOnLoadMethod]
        private static void InstallForEditor()
        {
            if (PlaifulLog.Sink == null) Install();
        }
#endif
    }
}
