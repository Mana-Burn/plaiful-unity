using System;

namespace PlaifulSdk
{
    /// <summary>
    /// The outcome of a Plaiful call: either <see cref="Ok"/> with a <see cref="Value"/>, or a failure with an
    /// <see cref="Error"/>. Network, configuration and sign-in failures are reported here and never thrown, so the
    /// game checks <see cref="Ok"/> and stays on its local path when it's false.
    /// </summary>
    /// <typeparam name="T">The value a successful call returns.</typeparam>
    public sealed class PlaifulResult<T>
    {
        private PlaifulResult(bool ok, T value, PlaifulError error, int status, CacheInfo cache = null)
        {
            Ok = ok;
            Value = value;
            Error = error;
            Status = status;
            Cache = cache;
        }

        /// <summary>True when the call succeeded and <see cref="Value"/> holds its result.</summary>
        public bool Ok { get; }

        /// <summary>The result of a successful call; the type's default when <see cref="Ok"/> is false.</summary>
        public T Value { get; }

        /// <summary>Why the call failed; null when <see cref="Ok"/> is true.</summary>
        public PlaifulError Error { get; }

        /// <summary>The HTTP status of the last response, or 0 when none was received (or no request was needed).</summary>
        public int Status { get; }

        /// <summary>
        /// For a call that reads through the SDK's disk cache (records, the OVID map): where the value came from, how
        /// old it is, and why it couldn't be refreshed. Null for every other call.
        /// </summary>
        public CacheInfo Cache { get; }

        /// <summary>True when the value is the SDK's kept copy (confirmed current, or served without the network).</summary>
        public bool FromCache => Cache != null && Cache.FromCache;

        /// <summary>A successful result.</summary>
        public static PlaifulResult<T> Success(T value, int status = 200)
        {
            return new PlaifulResult<T>(true, value, null, status);
        }

        /// <summary>A successful result read through the disk cache.</summary>
        public static PlaifulResult<T> Success(T value, int status, CacheInfo cache)
        {
            return new PlaifulResult<T>(true, value, null, status, cache);
        }

        /// <summary>A failed result.</summary>
        public static PlaifulResult<T> Failure(PlaifulError error)
        {
            if (error == null) throw new ArgumentNullException(nameof(error));
            return new PlaifulResult<T>(false, default, error, error.Status);
        }

        /// <summary>Transforms the value of a successful result (its <see cref="Cache"/> kept); a failure passes through unchanged.</summary>
        public PlaifulResult<TOut> Map<TOut>(Func<T, TOut> map)
        {
            if (map == null) throw new ArgumentNullException(nameof(map));
            return Ok ? PlaifulResult<TOut>.Success(map(Value), Status, Cache) : PlaifulResult<TOut>.Failure(Error);
        }

        /// <summary>The same failure as a result of another type. Throws when called on a success.</summary>
        public PlaifulResult<TOut> AsFailure<TOut>()
        {
            if (Ok) throw new InvalidOperationException("AsFailure was called on a successful result.");
            return PlaifulResult<TOut>.Failure(Error);
        }

        /// <summary>The value when <see cref="Ok"/>, otherwise <paramref name="fallback"/>.</summary>
        public T ValueOr(T fallback)
        {
            return Ok ? Value : fallback;
        }

        /// <inheritdoc />
        public override string ToString()
        {
            return Ok ? "Ok (" + Status + (Cache != null ? ", " + Cache : string.Empty) + ")" : "Failed: " + Error;
        }
    }

    /// <summary>Shorthands for building <see cref="PlaifulResult{T}"/> values.</summary>
    public static class PlaifulResult
    {
        /// <summary>A successful result.</summary>
        public static PlaifulResult<T> Success<T>(T value, int status = 200)
        {
            return PlaifulResult<T>.Success(value, status);
        }

        /// <summary>A failed result.</summary>
        public static PlaifulResult<T> Failure<T>(PlaifulError error)
        {
            return PlaifulResult<T>.Failure(error);
        }
    }
}
