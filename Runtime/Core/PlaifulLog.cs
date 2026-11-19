using System;

namespace PlaifulSdk
{
    /// <summary>How serious a log line from the SDK is.</summary>
    public enum PlaifulLogLevel
    {
        /// <summary>Normal progress worth a line in the console.</summary>
        Info,

        /// <summary>Something the developer should look at; the call still completed.</summary>
        Warning,

        /// <summary>A failure.</summary>
        Error,
    }

    /// <summary>
    /// Where the SDK writes its log lines. The Unity layer points <see cref="Sink"/> at the Unity console; set it to
    /// null to silence the SDK, or to your own logger.
    /// </summary>
    public static class PlaifulLog
    {
        /// <summary>Receives every log line. Null discards them.</summary>
        public static Action<PlaifulLogLevel, string> Sink { get; set; }

        /// <summary>Writes an info line.</summary>
        public static void Info(string message)
        {
            Write(PlaifulLogLevel.Info, message);
        }

        /// <summary>Writes a warning.</summary>
        public static void Warning(string message)
        {
            Write(PlaifulLogLevel.Warning, message);
        }

        /// <summary>Writes an error.</summary>
        public static void Error(string message)
        {
            Write(PlaifulLogLevel.Error, message);
        }

        private static void Write(PlaifulLogLevel level, string message)
        {
            var sink = Sink;
            if (sink == null) return;
            try
            {
                sink(level, "[Plaiful] " + message);
            }
            catch
            {
                // A broken logger must never break a call.
            }
        }
    }
}
