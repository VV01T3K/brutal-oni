using System;
using System.Collections.Concurrent;
using System.Threading;
using HarmonyLib;
using KMod;
using Newtonsoft.Json.Linq;

namespace BrutalOni.Bridge
{
    public sealed class BridgeMod : UserMod2
    {
        public override void OnLoad(Harmony harmony)
        {
            base.OnLoad(harmony);
            GameLog.Start();
            BridgeServer.Start();
        }
    }

    /// <summary>An error caused by the request, whose message is meant for the caller.</summary>
    internal sealed class BridgeException : Exception
    {
        internal BridgeException(string message) : base(message) { }
    }

    /// <summary>
    /// Game state may only be read on Unity's main thread, so the network threads queue their
    /// requests here and wait. Global.Update runs in the menu, in the colony and while paused.
    /// </summary>
    [HarmonyPatch(typeof(Global), "Update")]
    internal static class MainThread
    {
        private sealed class Request
        {
            internal string Method;
            internal JObject Args;
            internal JToken Result;
            internal Exception Error;
            internal volatile bool Abandoned;
            internal readonly ManualResetEventSlim Done = new ManualResetEventSlim();
        }

        private static readonly TimeSpan Timeout = TimeSpan.FromSeconds(20);
        private static readonly ConcurrentQueue<Request> Queue = new ConcurrentQueue<Request>();

        internal static JToken Run(string method, JObject args)
        {
            var request = new Request { Method = method, Args = args };
            Queue.Enqueue(request);
            if (!request.Done.Wait(Timeout))
            {
                request.Abandoned = true;
                throw new BridgeException("The game did not answer in time. It may be loading or saving; try again.");
            }
            if (request.Error is BridgeException) throw new BridgeException(request.Error.Message);
            if (request.Error != null) throw new BridgeException($"{method} failed inside the game: {request.Error.GetType().Name}: {request.Error.Message}");
            return request.Result;
        }

        // One request per frame, so a burst of calls is spread out instead of causing one long frame.
        private static void Postfix()
        {
            while (Queue.TryDequeue(out Request request))
            {
                if (request.Abandoned) continue;
                try
                {
                    request.Result = Reads.Run(request.Method, request.Args);
                }
                catch (Exception ex)
                {
                    // The caller gets the error; an exception escaping here would break Global.Update.
                    request.Error = ex;
                    if (!(ex is BridgeException)) UnityEngine.Debug.LogWarning($"[BrutalOni.Bridge] {request.Method} failed: {ex}");
                }
                request.Done.Set();
                return;
            }
        }
    }
}
