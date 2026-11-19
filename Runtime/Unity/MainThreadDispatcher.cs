using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Diagnostics;
using System.Runtime.CompilerServices;
using System.Threading;
using System.Threading.Tasks;
using UnityEngine;
using UnityEngine.LowLevel;

namespace PlaifulSdk
{
    /// <summary>
    /// Runs work on Unity's main thread, in play mode and in edit mode. The SDK does its Unity work here and completes
    /// every call here, whatever thread a network callback came back on, so game code that awaits on the main thread
    /// continues there.
    /// </summary>
    /// <remarks>
    /// Work is drained once per frame: from the player loop's Update in play mode and builds, and from
    /// <c>EditorApplication.update</c> in the editor. No GameObject is created.
    /// </remarks>
    public static class MainThreadDispatcher
    {
        private static readonly ConcurrentQueue<Action> Queue = new ConcurrentQueue<Action>();
        private static readonly List<PendingDelay> Delays = new List<PendingDelay>();
        private static readonly Stopwatch Clock = Stopwatch.StartNew();
        private static int _mainThreadId = -1;

        /// <summary>True once the dispatcher knows the main thread.</summary>
        public static bool IsInitialized => _mainThreadId != -1;

        /// <summary>True when called on Unity's main thread.</summary>
        public static bool IsMainThread => _mainThreadId == Thread.CurrentThread.ManagedThreadId;

        /// <summary>
        /// Records the main thread and hooks the per-frame drain. Called automatically before the first scene loads
        /// and when the editor loads scripts; call it yourself only from the main thread.
        /// </summary>
        public static void Initialize()
        {
            if (_mainThreadId == -1) _mainThreadId = Thread.CurrentThread.ManagedThreadId;
            InstallPlayerLoopSystem();
        }

        /// <summary>Queues <paramref name="action"/> to run on the main thread at the next drain.</summary>
        public static void Post(Action action)
        {
            if (action == null) throw new ArgumentNullException(nameof(action));
            Queue.Enqueue(action);
        }

        /// <summary>Runs <paramref name="action"/> on the main thread: now if already there, otherwise at the next drain.</summary>
        public static Task RunAsync(Action action)
        {
            if (action == null) throw new ArgumentNullException(nameof(action));
            return RunAsync(() =>
            {
                action();
                return true;
            });
        }

        /// <summary>Runs <paramref name="func"/> on the main thread and returns its result.</summary>
        public static Task<T> RunAsync<T>(Func<T> func)
        {
            if (func == null) throw new ArgumentNullException(nameof(func));
            if (IsMainThread)
            {
                try
                {
                    return Task.FromResult(func());
                }
                catch (Exception e)
                {
                    return Task.FromException<T>(e);
                }
            }

            var tcs = new TaskCompletionSource<T>(TaskCreationOptions.RunContinuationsAsynchronously);
            Post(() =>
            {
                try
                {
                    tcs.TrySetResult(func());
                }
                catch (Exception e)
                {
                    tcs.TrySetException(e);
                }
            });
            return tcs.Task;
        }

        /// <summary>
        /// <c>await MainThreadDispatcher.SwitchToMainThread();</c> continues on the main thread (immediately when
        /// already there).
        /// </summary>
        public static MainThreadAwaitable SwitchToMainThread()
        {
            return new MainThreadAwaitable();
        }

        /// <summary>
        /// Completes on the main thread after <paramref name="delay"/>. Measured with a monotonic clock and checked each
        /// frame, so it works in edit mode, play mode and WebGL (which has no thread pool timers).
        /// </summary>
        public static Task Delay(TimeSpan delay, CancellationToken cancellationToken = default)
        {
            if (cancellationToken.IsCancellationRequested) return Task.FromCanceled(cancellationToken);
            var pending = new PendingDelay(Clock.Elapsed + (delay < TimeSpan.Zero ? TimeSpan.Zero : delay), cancellationToken);
            lock (Delays) Delays.Add(pending);
            return pending.Source.Task;
        }

        /// <summary>
        /// Runs everything queued so far, and completes due delays. Called each frame; call it yourself only from
        /// the main thread (for example in a test that can't wait a frame).
        /// </summary>
        /// <returns>How many actions ran.</returns>
        public static int Pump()
        {
            if (!IsInitialized) Initialize();
            if (!IsMainThread) throw new InvalidOperationException("MainThreadDispatcher.Pump must be called on the main thread.");
            CompleteDueDelays();
            var ran = 0;
            var budget = Queue.Count;
            while (budget-- > 0 && Queue.TryDequeue(out var action))
            {
                ran++;
                try
                {
                    action();
                }
                catch (Exception e)
                {
                    UnityEngine.Debug.LogException(e);
                }
            }

            return ran;
        }

        private static void CompleteDueDelays()
        {
            List<PendingDelay> due = null;
            lock (Delays)
            {
                if (Delays.Count == 0) return;
                var now = Clock.Elapsed;
                for (var i = Delays.Count - 1; i >= 0; i--)
                {
                    var d = Delays[i];
                    if (d.Token.IsCancellationRequested || d.Due <= now)
                    {
                        (due = due ?? new List<PendingDelay>()).Add(d);
                        Delays.RemoveAt(i);
                    }
                }
            }

            if (due == null) return;
            foreach (var d in due)
            {
                if (d.Token.IsCancellationRequested) d.Source.TrySetCanceled(d.Token);
                else d.Source.TrySetResult(true);
            }
        }

        [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.SubsystemRegistration)]
        private static void InitializeForPlayer()
        {
            _mainThreadId = Thread.CurrentThread.ManagedThreadId;
            InstallPlayerLoopSystem();
        }

#if UNITY_EDITOR
        [UnityEditor.InitializeOnLoadMethod]
        private static void InitializeForEditor()
        {
            _mainThreadId = Thread.CurrentThread.ManagedThreadId;
            UnityEditor.EditorApplication.update -= EditorTick;
            UnityEditor.EditorApplication.update += EditorTick;
        }

        private static void EditorTick()
        {
            Pump();
        }
#endif

        private static void InstallPlayerLoopSystem()
        {
#if UNITY_EDITOR
            // Outside play mode the editor drains from EditorApplication.update; its player loop is left alone.
            if (!Application.isPlaying) return;
#endif
            var root = PlayerLoop.GetCurrentPlayerLoop();
            if (root.subSystemList == null) return;
            for (var i = 0; i < root.subSystemList.Length; i++)
            {
                var phase = root.subSystemList[i];
                if (phase.type != typeof(UnityEngine.PlayerLoop.Update)) continue;
                var systems = new List<PlayerLoopSystem>(phase.subSystemList ?? Array.Empty<PlayerLoopSystem>());
                if (systems.Exists(s => s.type == typeof(PlaifulDispatch))) return;
                systems.Add(new PlayerLoopSystem { type = typeof(PlaifulDispatch), updateDelegate = PlayerLoopTick });
                phase.subSystemList = systems.ToArray();
                root.subSystemList[i] = phase;
                PlayerLoop.SetPlayerLoop(root);
                return;
            }
        }

        private static void PlayerLoopTick()
        {
            Pump();
        }

        /// <summary>The marker type of the dispatcher's player loop system.</summary>
        private struct PlaifulDispatch
        {
        }

        private sealed class PendingDelay
        {
            public PendingDelay(TimeSpan due, CancellationToken token)
            {
                Due = due;
                Token = token;
                Source = new TaskCompletionSource<bool>();
            }

            public TimeSpan Due { get; }

            public CancellationToken Token { get; }

            public TaskCompletionSource<bool> Source { get; }
        }
    }

    /// <summary>The awaitable returned by <see cref="MainThreadDispatcher.SwitchToMainThread"/>.</summary>
    public readonly struct MainThreadAwaitable
    {
        /// <summary>Gets the awaiter.</summary>
        public MainThreadAwaiter GetAwaiter()
        {
            return new MainThreadAwaiter();
        }
    }

    /// <summary>The awaiter for <see cref="MainThreadAwaitable"/>.</summary>
    public readonly struct MainThreadAwaiter : INotifyCompletion
    {
        /// <summary>True when already on the main thread.</summary>
        public bool IsCompleted => MainThreadDispatcher.IsMainThread;

        /// <summary>Schedules the continuation on the main thread.</summary>
        public void OnCompleted(Action continuation)
        {
            MainThreadDispatcher.Post(continuation);
        }

        /// <summary>Ends the await.</summary>
        public void GetResult()
        {
        }
    }
}
