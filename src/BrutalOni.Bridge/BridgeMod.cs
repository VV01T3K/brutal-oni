using System;
using System.Collections.Concurrent;
using System.Diagnostics;
using System.Threading;
using System.Threading.Tasks;
using HarmonyLib;
using KMod;
using Newtonsoft.Json.Linq;
using UnityEngine;

namespace BrutalOni.Bridge
{
    public sealed class BridgeMod : UserMod2
    {
        private static int _stopped;

        public override void OnLoad(Harmony harmony)
        {
            base.OnLoad(harmony);
            GameLog.Start();
            BridgeServer.Start();
            Application.quitting += Shutdown;
            App.OnPreLoadScene += OnPreLoadScene;
        }

        private static void OnPreLoadScene()
        {
            if (Game.Instance != null) EventFeed.RecordColonyUnloaded();
        }

        internal static void Shutdown()
        {
            if (Interlocked.Exchange(ref _stopped, 1) != 0) return;
            Application.quitting -= Shutdown;
            App.OnPreLoadScene -= OnPreLoadScene;
            MainThread.Stop();
            GameLog.Stop();
            BridgeServer.Stop();
        }
    }

    /// <summary>An error caused by the request, whose message is meant for the caller.</summary>
    internal sealed class BridgeException : Exception
    {
        internal BridgeException(string message) : base(message) { }
    }

    /// <summary>
    /// Game state may only be read on Unity's main thread, so network threads queue requests here
    /// and wait. Global.Update runs in the menu, in the colony and while paused. Multiple queued
    /// requests share a small per-frame time budget so batches finish quickly without hitching frames.
    /// </summary>
    [HarmonyPatch(typeof(Global), "Update")]
    internal static class MainThread
    {
        internal sealed class Pending
        {
            internal string Method;
            internal JObject Args;
            internal volatile bool Abandoned;
            internal readonly TaskCompletionSource<JToken> Done = new TaskCompletionSource<JToken>(TaskCreationOptions.RunContinuationsAsynchronously);
        }

        internal const int TimeoutMs = 20_000;
        private const int MaxQueuedRequests = 64;
        private const int FrameBudgetMs = 4;
        private static readonly long FrameBudgetTicks = Stopwatch.Frequency * FrameBudgetMs / 1000;

        private static readonly ConcurrentQueue<Pending> Queue = new ConcurrentQueue<Pending>();
        private static int _queued;
        private static volatile bool _stopped;

        internal static Pending Enqueue(string method, JObject args)
        {
            if (_stopped) throw new BridgeException("The game is closing.");
            if (Interlocked.Increment(ref _queued) > MaxQueuedRequests)
            {
                Interlocked.Decrement(ref _queued);
                throw new BridgeException("Too many requests queued; try again.");
            }
            var request = new Pending { Method = method, Args = args };
            Queue.Enqueue(request);
            if (_stopped) FailQueued();
            return request;
        }

        internal static JToken Await(Pending request, int timeoutMs, CancellationToken cancel)
        {
            try
            {
                if (!request.Done.Task.Wait(Math.Max(0, timeoutMs), cancel))
                {
                    request.Abandoned = true;
                    throw new BridgeException("The game did not answer in time. It may be loading or saving; try again.");
                }
            }
            catch (OperationCanceledException)
            {
                request.Abandoned = true;
                throw new BridgeException("The game is closing.");
            }
            catch (AggregateException)
            {
                // Unwrapped below by GetAwaiter().GetResult().
            }

            try
            {
                return request.Done.Task.GetAwaiter().GetResult();
            }
            catch (BridgeException)
            {
                throw;
            }
            catch (Exception ex)
            {
                throw new BridgeException($"{request.Method} failed inside the game: {ex.GetType().Name}: {ex.Message}");
            }
        }

        internal static JToken Run(string method, JObject args, CancellationToken cancel) =>
            Await(Enqueue(method, args), TimeoutMs, cancel);

        internal static void Stop()
        {
            _stopped = true;
            FailQueued();
        }

        private static void FailQueued()
        {
            while (Queue.TryDequeue(out Pending request))
            {
                Interlocked.Decrement(ref _queued);
                request.Done.TrySetException(new BridgeException("The game is closing."));
            }
        }

        private static bool IsTransitioning() =>
            App.isLoading || KMonoBehaviour.isLoadingScene || (Game.Instance != null && Game.Instance.IsLoading());

        private static void Postfix()
        {
            if (_stopped || App.IsExiting || Game.IsQuitting())
            {
                BridgeMod.Shutdown();
                return;
            }
            if (Queue.IsEmpty || IsTransitioning()) return;

            long deadline = Stopwatch.GetTimestamp() + FrameBudgetTicks;
            while (Queue.TryDequeue(out Pending request))
            {
                Interlocked.Decrement(ref _queued);
                if (request.Abandoned) continue;
                try
                {
                    request.Done.TrySetResult(Reads.Run(request.Method, request.Args));
                }
                catch (Exception ex)
                {
                    // The caller gets the error; an exception escaping here would break Global.Update.
                    request.Done.TrySetException(ex);
                    if (!(ex is BridgeException)) UnityEngine.Debug.LogWarning($"[BrutalOni.Bridge] {request.Method} failed: {ex}");
                }
                if (Stopwatch.GetTimestamp() >= deadline) break;
            }
        }
    }
}
