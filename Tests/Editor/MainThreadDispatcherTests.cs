using System;
using System.Collections;
using System.Threading;
using System.Threading.Tasks;
using NUnit.Framework;
using UnityEngine.TestTools;

namespace PlaifulSdk.Tests
{
    public class MainThreadDispatcherTests
    {
        [Test]
        public void Knows_the_main_thread_in_edit_mode()
        {
            Assert.IsTrue(MainThreadDispatcher.IsInitialized);
            Assert.IsTrue(MainThreadDispatcher.IsMainThread);
        }

        [UnityTest]
        public IEnumerator Runs_work_posted_from_another_thread_on_the_main_thread()
        {
            var mainId = Thread.CurrentThread.ManagedThreadId;
            var ranOn = -1;
            var posted = Task.Run(() => MainThreadDispatcher.Post(() => ranOn = Thread.CurrentThread.ManagedThreadId));
            yield return TestSupport.Await(posted);
            var deadline = DateTime.UtcNow.AddSeconds(5);
            while (ranOn == -1 && DateTime.UtcNow < deadline) yield return null;
            Assert.AreEqual(mainId, ranOn);
        }

        [UnityTest]
        public IEnumerator Switch_to_main_thread_resumes_a_pool_thread_continuation_on_the_main_thread()
        {
            var mainId = Thread.CurrentThread.ManagedThreadId;
            var task = Task.Run(async () =>
            {
                var before = Thread.CurrentThread.ManagedThreadId;
                await MainThreadDispatcher.SwitchToMainThread();
                return Tuple.Create(before, Thread.CurrentThread.ManagedThreadId);
            });
            yield return TestSupport.Await(task);
            Assert.AreNotEqual(mainId, task.Result.Item1);
            Assert.AreEqual(mainId, task.Result.Item2);
        }

        [UnityTest]
        public IEnumerator Run_async_returns_the_result_and_the_exception()
        {
            var value = Task.Run(() => MainThreadDispatcher.RunAsync(() => MainThreadDispatcher.IsMainThread));
            yield return TestSupport.Await(value);
            Assert.IsTrue(value.Result);

            var failing = Task.Run(() => MainThreadDispatcher.RunAsync<int>(() => throw new InvalidOperationException("no")));
            var deadline = DateTime.UtcNow.AddSeconds(5);
            while (!failing.IsCompleted && DateTime.UtcNow < deadline) yield return null;
            Assert.IsTrue(failing.IsFaulted);
        }

        [UnityTest]
        public IEnumerator Delay_completes_on_the_main_thread_after_the_time_and_can_be_cancelled()
        {
            var mainId = Thread.CurrentThread.ManagedThreadId;
            var started = DateTime.UtcNow;
            var resumedOn = -1;
            var delay = WaitThenRecordThread(TimeSpan.FromMilliseconds(150), id => resumedOn = id);
            yield return TestSupport.Await(delay);
            Assert.GreaterOrEqual((DateTime.UtcNow - started).TotalMilliseconds, 140);
            Assert.AreEqual(mainId, resumedOn);

            var cts = new CancellationTokenSource();
            var cancelled = MainThreadDispatcher.Delay(TimeSpan.FromSeconds(30), cts.Token);
            cts.Cancel();
            var deadline = DateTime.UtcNow.AddSeconds(5);
            while (!cancelled.IsCompleted && DateTime.UtcNow < deadline) yield return null;
            Assert.IsTrue(cancelled.IsCanceled);
        }

        // Started on the main thread, as game code is: the await resumes there through Unity's synchronization context.
        private static async Task WaitThenRecordThread(TimeSpan delay, Action<int> record)
        {
            await MainThreadDispatcher.Delay(delay);
            record(Thread.CurrentThread.ManagedThreadId);
        }

        [Test]
        public void Pump_runs_queued_work_immediately()
        {
            var ran = false;
            MainThreadDispatcher.Post(() => ran = true);
            MainThreadDispatcher.Pump();
            Assert.IsTrue(ran);
        }
    }
}
