using System.Threading.Tasks;

namespace PlaifulSdk.Samples
{
    /// <summary>Starts Plaiful once for both quickstart parts, so they can share a scene.</summary>
    public static class QuickstartBoot
    {
        private static Task<PlaifulResult<EnvironmentConfig>> _start;

        /// <summary>
        /// The one <see cref="Plaiful.StartAsync"/> of this play session: reads the config and signs the player in (the
        /// player saved on this device, or a new anonymous one).
        /// </summary>
        public static Task<PlaifulResult<EnvironmentConfig>> StartOnce()
        {
            if (_start == null || !Plaiful.IsStarted && _start.IsCompleted) _start = Plaiful.StartAsync();
            return _start;
        }
    }
}
