using System;

namespace PlaifulSdk
{
    /// <summary>
    /// The live socket's reconnect schedule: exponential from <see cref="BaseDelay"/> (1 s), doubling to
    /// <see cref="MaxDelay"/> (30 s), with up to <see cref="JitterFraction"/> of each delay taken off so a fleet of clients
    /// doesn't reconnect in step (30 s becomes 24 to 30 s). A successful handshake resets it.
    /// </summary>
    public sealed class ReconnectBackoff
    {
        /// <summary>The first delay. Default 1 s.</summary>
        public TimeSpan BaseDelay { get; set; } = TimeSpan.FromSeconds(1);

        /// <summary>The longest delay. Default 30 s.</summary>
        public TimeSpan MaxDelay { get; set; } = TimeSpan.FromSeconds(30);

        /// <summary>The share of a delay taken off as jitter, at most (0 to 1). Default 0.2.</summary>
        public double JitterFraction { get; set; } = 0.2;

        /// <summary>How many reconnects were scheduled since the last <see cref="Reset"/>.</summary>
        public int Attempt { get; private set; }

        /// <summary>The delay before reconnect number <paramref name="attempt"/> + 1 (0 for the first), for a jitter in [0, 1).</summary>
        public TimeSpan DelayFor(int attempt, double jitter = 0)
        {
            var exponent = Math.Min(Math.Max(attempt, 0), 20);
            var ms = BaseDelay.TotalMilliseconds * Math.Pow(2, exponent);
            var capped = Math.Min(ms, MaxDelay.TotalMilliseconds);
            var j = Math.Max(0, Math.Min(jitter, 1)) * Math.Max(0, Math.Min(JitterFraction, 1)) * capped;
            return TimeSpan.FromMilliseconds(capped - j);
        }

        /// <summary>The next delay, counting the attempt.</summary>
        public TimeSpan Next(double jitter = 0)
        {
            var d = DelayFor(Attempt, jitter);
            Attempt++;
            return d;
        }

        /// <summary>Starts the schedule over (after a successful handshake).</summary>
        public void Reset()
        {
            Attempt = 0;
        }
    }
}
