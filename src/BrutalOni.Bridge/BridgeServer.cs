using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Net;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Text;
using System.Threading;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;
using UnityEngine;

namespace BrutalOni.Bridge
{
    /// <summary>
    /// One JSON object per line over TCP, on 127.0.0.1 only:
    ///   {"token": "...", "method": "rockets", "args": {}}  ->  {"ok": true, "result": ...} or {"ok": false, "error": "..."}
    /// Connections stay open for many requests. The port is chosen by the OS and the token is new on
    /// every launch. Both are in the session file, which only programs running as this user can read.
    /// </summary>
    internal static class BridgeServer
    {
        private const int MaxRequestBytes = 64 * 1024;
        private const int MaxClients = 16;
        private const int MaxBatch = 20;
        private const int IdleTimeoutMs = 300_000;
        private const int LineTimeoutMs = 5_000;
        private const int WriteTimeoutMs = 5_000;
        private const int ReadBufferBytes = 4096;
        private const int WriteBufferBytes = 16 * 1024;

        private static readonly UTF8Encoding Utf8 = new UTF8Encoding(false);
        private static readonly object StateLock = new object();
        private static readonly HashSet<TcpClient> Clients = new HashSet<TcpClient>();
        private static CancellationTokenSource _stop;
        private static TcpListener _listener;
        private static byte[] _tokenBytes;
        private static bool _started;
        private static volatile bool _stopped;

        internal static string SessionPath
        {
            get
            {
                string path = Environment.GetEnvironmentVariable("BRUTAL_ONI_BRIDGE_FILE");
                return string.IsNullOrWhiteSpace(path) ? Path.Combine(Application.persistentDataPath, "brutal-oni-bridge.json") : path;
            }
        }

        internal static void Start()
        {
            lock (StateLock)
            {
                if (_started) return;
                _started = true;
                _stopped = false;
                _stop = new CancellationTokenSource();
            }

            var secret = new byte[32];
            using (var random = RandomNumberGenerator.Create()) random.GetBytes(secret);
            string token = Convert.ToBase64String(secret);
            _tokenBytes = Utf8.GetBytes(token);

            var listener = new TcpListener(IPAddress.Loopback, 0);
            listener.Start();
            _listener = listener;
            int port = ((IPEndPoint)listener.LocalEndpoint).Port;
            string sessionPath = SessionPath;
            var session = new JObject { ["port"] = port, ["token"] = token, ["pid"] = Process.GetCurrentProcess().Id };
            File.WriteAllText(sessionPath, session.ToString(Formatting.None));

            new Thread(() => Accept(listener)) { IsBackground = true, Name = "BrutalOni.Bridge" }.Start();
            UnityEngine.Debug.Log($"[BrutalOni.Bridge] Listening on 127.0.0.1:{port}; session file {sessionPath}");
        }

        internal static void Stop()
        {
            TcpClient[] active;
            lock (StateLock)
            {
                if (!_started || _stopped) return;
                _stopped = true;
                _stop?.Cancel();
                active = new TcpClient[Clients.Count];
                Clients.CopyTo(active);
                Clients.Clear();
            }
            try { _listener?.Stop(); } catch (SocketException) { } catch (ObjectDisposedException) { }
            foreach (TcpClient client in active)
            {
                try { client.Close(); } catch (Exception) { }
            }
        }

        private static void Accept(TcpListener listener)
        {
            while (!_stopped)
            {
                TcpClient client;
                try { client = listener.AcceptTcpClient(); }
                catch (SocketException ex) when (ex.SocketErrorCode == SocketError.ConnectionReset) { continue; /* It gave up before being accepted. */ }
                catch (ObjectDisposedException) { return; }
                catch (SocketException ex)
                {
                    // An exception escaping a thread would close the game.
                    if (!_stopped) UnityEngine.Debug.LogError($"[BrutalOni.Bridge] Stopped listening: {ex.Message}");
                    return;
                }

                bool accepted;
                lock (StateLock)
                {
                    accepted = !_stopped && Clients.Count < MaxClients;
                    if (accepted) Clients.Add(client);
                }
                if (!accepted)
                {
                    try { client.Close(); } catch (Exception) { }
                    continue;
                }

                new Thread(() => Serve(client)) { IsBackground = true, Name = "BrutalOni.Bridge client" }.Start();
            }
        }

        private static void Serve(TcpClient client)
        {
            try
            {
                using (client)
                {
                    client.NoDelay = true;
                    try { client.Client.SetSocketOption(SocketOptionLevel.Socket, SocketOptionName.KeepAlive, true); }
                    catch (SocketException) { }

                    NetworkStream stream = client.GetStream();
                    stream.WriteTimeout = WriteTimeoutMs;
                    using var writer = new StreamWriter(stream, Utf8, WriteBufferBytes, leaveOpen: true) { AutoFlush = false, NewLine = "\n" };

                    var buffer = new byte[ReadBufferBytes];
                    int pos = 0, len = 0;
                    string line;
                    while (!_stopped && (line = ReadLine(stream, buffer, ref pos, ref len)) != null)
                    {
                        if (!AnswerAndWrite(line, client.Client, writer)) return;
                    }
                }
            }
            catch (IOException) { /* The client went away or timed out. */ }
            catch (ObjectDisposedException) { /* Server stopped while serving. */ }
            finally
            {
                lock (StateLock) Clients.Remove(client);
            }
        }

        /// <summary>
        /// Reads one newline-terminated UTF-8 line. Uses a long idle timeout between requests and a
        /// short timeout once bytes of a request start arriving, so persistent clients stay open while
        /// stalled senders are cut off promptly.
        /// </summary>
        private static string ReadLine(NetworkStream stream, byte[] buffer, ref int pos, ref int len)
        {
            MemoryStream line = null;
            while (true)
            {
                if (pos < len)
                {
                    int newline = Array.IndexOf(buffer, (byte)'\n', pos, len - pos);
                    if (newline >= 0)
                    {
                        int chunk = newline - pos;
                        if (line == null)
                        {
                            if (chunk > MaxRequestBytes) return null;
                            int trimmed = chunk > 0 && buffer[newline - 1] == (byte)'\r' ? chunk - 1 : chunk;
                            string text = Utf8.GetString(buffer, pos, trimmed);
                            pos = newline + 1;
                            return text;
                        }
                        if (line.Length + chunk > MaxRequestBytes) return null;
                        line.Write(buffer, pos, chunk);
                        pos = newline + 1;
                        return DecodeLine(line);
                    }

                    int available = len - pos;
                    line ??= new MemoryStream(Math.Min(available * 2, MaxRequestBytes));
                    if (line.Length + available > MaxRequestBytes) return null;
                    line.Write(buffer, pos, available);
                    pos = len = 0;
                }

                stream.ReadTimeout = line == null ? IdleTimeoutMs : LineTimeoutMs;
                int read = stream.Read(buffer, 0, buffer.Length);
                if (read <= 0) return null;
                pos = 0;
                len = read;
            }
        }

        private static string DecodeLine(MemoryStream line)
        {
            byte[] bytes = line.GetBuffer();
            int count = (int)line.Length;
            if (count > 0 && bytes[count - 1] == (byte)'\r') count--;
            return Utf8.GetString(bytes, 0, count);
        }

        private static bool AnswerAndWrite(string line, Socket socket, StreamWriter writer)
        {
            bool trusted = false;
            try
            {
                JObject request = JObject.Parse(line);
                if (request["token"]?.Type != JTokenType.String || !SameToken((string)request["token"]))
                {
                    WriteReply(writer, ok: false, null, "Wrong token.");
                    return false;
                }
                trusted = true;
                if (request["method"]?.Type != JTokenType.String)
                {
                    WriteReply(writer, ok: false, null, "'method' must be text.");
                    return true;
                }
                string method = (string)request["method"];
                JObject args = request["args"] as JObject ?? new JObject();
                CancellationToken stop = _stop.Token;

                JToken result;
                if (method == "log")
                {
                    result = GameLog.Read(args);
                }
                else if (method == "wait")
                {
                    result = EventFeed.Wait(args, () => IsDisconnected(socket), stop);
                    if (result == null) return false;
                }
                else if (method == "batch")
                {
                    result = RunBatch(args, stop);
                }
                else
                {
                    result = MainThread.Run(method, args, stop);
                }

                WriteReply(writer, ok: true, result, null);
                return true;
            }
            catch (JsonException ex)
            {
                WriteReply(writer, ok: false, null, "Not a valid request: " + ex.Message);
                return trusted;
            }
            catch (BridgeException ex)
            {
                WriteReply(writer, ok: false, null, ex.Message);
                return trusted;
            }
        }

        /// <summary>
        /// Enqueues all main-thread reads in the batch together so MainThread.Postfix can run them
        /// within its per-frame time budget instead of waiting one frame per read.
        /// </summary>
        private static JToken RunBatch(JObject args, CancellationToken stop)
        {
            if (!(args["calls"] is JArray calls) || calls.Count < 1 || calls.Count > MaxBatch)
                throw new BridgeException($"'calls' must be a list of 1 to {MaxBatch} reads.");

            var results = new JObject[calls.Count];
            var pending = new MainThread.Pending[calls.Count];

            for (int i = 0; i < calls.Count; i++)
            {
                if (!(calls[i] is JObject call))
                {
                    results[i] = new JObject { ["ok"] = false, ["error"] = "Each call must be an object." };
                    continue;
                }
                JToken methodToken = call["method"] ?? call["read"];
                if (methodToken?.Type != JTokenType.String)
                {
                    results[i] = new JObject { ["ok"] = false, ["error"] = "'method' must be text." };
                    continue;
                }
                string method = (string)methodToken;
                JObject callArgs = call["args"] as JObject ?? new JObject();
                if (method == "batch" || method == "wait")
                {
                    results[i] = new JObject { ["ok"] = false, ["error"] = $"'{method}' cannot be used inside a batch." };
                    continue;
                }
                if (method == "log")
                {
                    try { results[i] = new JObject { ["ok"] = true, ["result"] = GameLog.Read(callArgs) }; }
                    catch (BridgeException ex) { results[i] = new JObject { ["ok"] = false, ["error"] = ex.Message }; }
                    continue;
                }
                try { pending[i] = MainThread.Enqueue(method, callArgs); }
                catch (BridgeException ex) { results[i] = new JObject { ["ok"] = false, ["error"] = ex.Message }; }
            }

            long deadline = Stopwatch.GetTimestamp() + Stopwatch.Frequency * MainThread.TimeoutMs / 1000;
            for (int i = 0; i < pending.Length; i++)
            {
                if (pending[i] == null) continue;
                int remainingMs = (int)Math.Max(0, (deadline - Stopwatch.GetTimestamp()) * 1000 / Stopwatch.Frequency);
                try
                {
                    JToken value = MainThread.Await(pending[i], remainingMs, stop);
                    results[i] = new JObject { ["ok"] = true, ["result"] = value };
                }
                catch (BridgeException ex)
                {
                    results[i] = new JObject { ["ok"] = false, ["error"] = ex.Message };
                }
            }

            return new JArray(results);
        }

        private static void WriteReply(StreamWriter writer, bool ok, JToken result, string error)
        {
            using (var json = new JsonTextWriter(writer) { Formatting = Formatting.None, CloseOutput = false })
            {
                json.WriteStartObject();
                json.WritePropertyName("ok");
                json.WriteValue(ok);
                if (ok)
                {
                    json.WritePropertyName("result");
                    result.WriteTo(json);
                }
                else
                {
                    json.WritePropertyName("error");
                    json.WriteValue(error);
                }
                json.WriteEndObject();
            }
            writer.Write('\n');
            writer.Flush();
        }

        private static bool IsDisconnected(Socket socket)
        {
            try { return socket.Poll(0, SelectMode.SelectRead) && socket.Available == 0; }
            catch (ObjectDisposedException) { return true; }
            catch (SocketException) { return true; }
        }

        private static bool SameToken(string token) =>
            CryptographicOperations.FixedTimeEquals(Utf8.GetBytes(token), _tokenBytes);
    }
}
