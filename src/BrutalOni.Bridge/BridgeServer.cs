using System;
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
    /// The port is chosen by the OS and the token is new on every launch. Both are in the session file,
    /// which only programs running as this user can find and read.
    /// </summary>
    internal static class BridgeServer
    {
        private const int MaxRequestChars = 64 * 1024;
        private static string _token;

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
            var secret = new byte[32];
            using (var random = RandomNumberGenerator.Create()) random.GetBytes(secret);
            _token = Convert.ToBase64String(secret);

            var listener = new TcpListener(IPAddress.Loopback, 0);
            listener.Start();
            int port = ((IPEndPoint)listener.LocalEndpoint).Port;
            string sessionPath = SessionPath;
            var session = new JObject { ["port"] = port, ["token"] = _token, ["pid"] = System.Diagnostics.Process.GetCurrentProcess().Id };
            File.WriteAllText(sessionPath, session.ToString(Formatting.None));

            new Thread(() => Accept(listener)) { IsBackground = true, Name = "BrutalOni.Bridge" }.Start();
            Debug.Log($"[BrutalOni.Bridge] Listening on 127.0.0.1:{port}; session file {sessionPath}");
        }

        private static void Accept(TcpListener listener)
        {
            while (true)
            {
                TcpClient client;
                try { client = listener.AcceptTcpClient(); }
                catch (SocketException ex) when (ex.SocketErrorCode == SocketError.ConnectionReset) { continue; /* It gave up before being accepted. */ }
                catch (SocketException ex)
                {
                    // An exception escaping a thread would close the game.
                    Debug.LogError($"[BrutalOni.Bridge] Stopped listening: {ex.Message}");
                    return;
                }
                new Thread(() => Serve(client)) { IsBackground = true, Name = "BrutalOni.Bridge client" }.Start();
            }
        }

        private static void Serve(TcpClient client)
        {
            using (client)
            {
                try
                {
                    client.NoDelay = true;
                    var utf8 = new UTF8Encoding(false);
                    using var reader = new StreamReader(client.GetStream(), utf8);
                    using var writer = new StreamWriter(client.GetStream(), utf8) { AutoFlush = true, NewLine = "\n" };
                    string line;
                    while ((line = ReadLine(reader)) != null)
                    {
                        JObject reply = Answer(line, out bool trusted);
                        writer.WriteLine(reply.ToString(Formatting.None));
                        if (!trusted) return;
                    }
                }
                catch (IOException) { /* The client went away. */ }
            }
        }

        private static string ReadLine(StreamReader reader)
        {
            var line = new StringBuilder();
            int c;
            while ((c = reader.Read()) != -1)
            {
                if (c == '\n') return line.ToString();
                if (line.Length >= MaxRequestChars) return null;
                line.Append((char)c);
            }
            return null;
        }

        private static JObject Answer(string line, out bool trusted)
        {
            trusted = false;
            try
            {
                JObject request = JObject.Parse(line);
                if (request["token"]?.Type != JTokenType.String || !SameToken((string)request["token"])) return Failure("Wrong token.");
                trusted = true;
                if (request["method"]?.Type != JTokenType.String) return Failure("'method' must be text.");
                JToken result = MainThread.Run((string)request["method"], request["args"] as JObject ?? new JObject());
                return new JObject { ["ok"] = true, ["result"] = result };
            }
            catch (JsonException ex) { return Failure("Not a valid request: " + ex.Message); }
            catch (BridgeException ex) { return Failure(ex.Message); }
        }

        private static bool SameToken(string token) =>
            CryptographicOperations.FixedTimeEquals(Encoding.UTF8.GetBytes(token), Encoding.UTF8.GetBytes(_token));

        private static JObject Failure(string message) => new JObject { ["ok"] = false, ["error"] = message };
    }
}
