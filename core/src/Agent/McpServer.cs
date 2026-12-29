using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net;
using System.Security.Cryptography;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;

namespace Vistara.Core.Agent
{
    public sealed record Answer(string Text, byte[]? Picture = null, bool IsError = false);

    /// Lets an AI assistant on this computer use the tools of the Studio: MCP over HTTP, only for who knows the key.
    public sealed class McpServer : IDisposable
    {
        public const int DefaultPort = 45833;
        const int MostBytes = 4 << 20;
        /// The newest one first.
        static readonly string[] Versions = { "2025-06-18", "2025-03-26", "2024-11-05" };

        readonly HttpListener listener = new HttpListener();
        readonly byte[] key;
        readonly Func<string, JObject, Task<Answer>> run;
        /// One after the other, or an assistant that sends 2 steps at once would build on a home that is changing.
        readonly SemaphoreSlim turn = new SemaphoreSlim(1);
        int waiting;

        /// Run is called on any thread. If the port is taken, one of the next is used.
        public McpServer(string key, Func<string, JObject, Task<Answer>> run, int port = DefaultPort)
        {
            (this.key, this.run) = (Encoding.UTF8.GetBytes("Bearer " + key), run);
            for (var i = 0; ; i++)
                try
                {
                    listener = new HttpListener();
                    // Not localhost: another program could answer there over IPv6.
                    listener.Prefixes.Add($"http://127.0.0.1:{port + i}/");
                    listener.Start();
                    Port = port + i;
                    break;
                }
                catch (Exception e) when (i < 20 && (e is HttpListenerException || e is System.Net.Sockets.SocketException))
                {
                    listener.Close();
                }
            _ = Task.Run(Accept);
        }

        public int Port { get; }
        public string Address => $"http://127.0.0.1:{Port}/mcp";
        public long Calls { get; private set; }

        /// The key of this user, made on the first start.
        public static string KeyIn(string folder)
        {
            var file = Path.Combine(folder, "agent-key");
            if (File.Exists(file) && File.ReadAllText(file).Trim() is { Length: 64 } there)
                return there;
            // Makes the folder private.
            Sync.Identity.Open(folder);
            var made = NewKey();
            File.WriteAllText(file, made);
            return made;
        }

        static string NewKey()
        {
            var bytes = new byte[32];
            using var random = RandomNumberGenerator.Create();
            random.GetBytes(bytes);
            return string.Concat(bytes.Select(b => b.ToString("x2")));
        }

        async Task Accept()
        {
            while (listener.IsListening)
                try
                {
                    var context = await listener.GetContextAsync().ConfigureAwait(false);
                    _ = Task.Run(() => Serve(context));
                }
                catch (Exception e) when (e is HttpListenerException || e is ObjectDisposedException || e is InvalidOperationException)
                {
                    if (!listener.IsListening)
                        return;
                }
        }

        async Task Serve(HttpListenerContext context)
        {
            var (request, response) = (context.Request, context.Response);
            try
            {
                var (status, body) = await Reply(request).ConfigureAwait(false);
                response.StatusCode = status;
                // Tells clients that look for a login page that there is none.
                if (status == 401)
                    response.AddHeader("WWW-Authenticate", "Bearer");
                if (body != null)
                {
                    var bytes = Encoding.UTF8.GetBytes(body);
                    response.ContentType = "application/json";
                    response.ContentLength64 = bytes.Length;
                    await response.OutputStream.WriteAsync(bytes, 0, bytes.Length).ConfigureAwait(false);
                }
                response.Close();
            }
            catch (Exception e) when (e is IOException || e is HttpListenerException || e is ObjectDisposedException || e is InvalidOperationException)
            {
                // The assistant did not wait for it.
            }
        }

        async Task<(int, string?)> Reply(HttpListenerRequest request)
        {
            // A web page in the browser of the user can reach this address as well.
            if (request.Headers["Origin"] is { } origin && Uri.TryCreate(origin, UriKind.Absolute, out var from) && from.Scheme.StartsWith("http", StringComparison.Ordinal) && !from.IsLoopback)
                return (403, null);
            if (!CryptographicOperations.FixedTimeEquals(Encoding.UTF8.GetBytes(request.Headers["Authorization"] ?? ""), key))
                return (401, null);
            if (request.Url?.AbsolutePath.TrimEnd('/') != "/mcp")
                return (404, null);
            if (request.HttpMethod != "POST")
                return (405, null);
            JToken message;
            try
            {
                message = await Read(request).ConfigureAwait(false);
            }
            catch (Exception e) when (e is JsonException || e is FormatException)
            {
                return (400, Write(Error(null, -32700, "Not JSON, or too long.")));
            }
            var replies = new List<JObject>();
            foreach (var one in message is JArray all ? all.ToArray() : new[] { message })
                if (await Reply(one as JObject).ConfigureAwait(false) is { } reply)
                    replies.Add(reply);
            return replies.Count == 0 ? (202, null) : (200, Write(message is JArray ? new JArray(replies) : (JToken)replies[0]));
        }

        static string Write(JToken json) => json.ToString(Formatting.None);

        static async Task<JToken> Read(HttpListenerRequest request)
        {
            var bytes = new MemoryStream();
            var part = new byte[81920];
            int count;
            while ((count = await request.InputStream.ReadAsync(part, 0, part.Length).ConfigureAwait(false)) > 0)
            {
                if (bytes.Length + count > MostBytes)
                    throw new FormatException("Too long.");
                bytes.Write(part, 0, count);
            }
            // Dates stay as they were written.
            using var reader = new JsonTextReader(new StringReader(Encoding.UTF8.GetString(bytes.ToArray()))) { DateParseHandling = DateParseHandling.None, MaxDepth = 32 };
            return JToken.ReadFrom(reader);
        }

        static JObject Error(JToken? id, int code, string message) => new JObject { ["jsonrpc"] = "2.0", ["id"] = id ?? JValue.CreateNull(), ["error"] = new JObject { ["code"] = code, ["message"] = message } };

        async Task<JObject?> Reply(JObject? message)
        {
            var id = message?["id"];
            if (message?["method"] is not JValue { Type: JTokenType.String } method)
                return id == null || message!["result"] != null || message["error"] != null ? null : Error(id, -32600, "There is no method.");
            // Notifications want no answer.
            if (id == null)
                return null;
            var of = message["params"] as JObject ?? new JObject();
            JObject result;
            switch ((string)method!)
            {
                case "initialize":
                    result = new JObject
                    {
                        ["protocolVersion"] = Versions.Contains(of["protocolVersion"]?.ToString()) ? of["protocolVersion"]!.ToString() : Versions[0],
                        ["capabilities"] = new JObject { ["tools"] = new JObject() },
                        ["serverInfo"] = new JObject { ["name"] = "vistara", ["version"] = "0.1.0" },
                        ["instructions"] = AgentTools.Instructions,
                    };
                    break;
                case "ping":
                    result = new JObject();
                    break;
                case "tools/list":
                    result = new JObject { ["tools"] = AgentTools.List() };
                    break;
                case "tools/call":
                    result = await Call(of["name"]?.ToString() ?? "", of["arguments"] as JObject ?? new JObject()).ConfigureAwait(false);
                    break;
                default:
                    return Error(id, -32601, "There is no such method.");
            }
            return new JObject { ["jsonrpc"] = "2.0", ["id"] = id, ["result"] = result };
        }

        async Task<JObject> Call(string name, JObject arguments)
        {
            Answer answer;
            if (Interlocked.Increment(ref waiting) > 50)
                answer = new Answer("Too many calls at once. Wait for the answers.", null, true);
            else
            {
                await turn.WaitAsync().ConfigureAwait(false);
                try
                {
                    Calls++;
                    answer = await run(name, arguments).ConfigureAwait(false);
                }
                catch (Exception e)
                {
                    // The assistant can read it and try something else. The Studio must go on.
                    answer = new Answer(e.Message, null, true);
                }
                finally
                {
                    turn.Release();
                }
            }
            Interlocked.Decrement(ref waiting);
            var content = new JArray();
            if (answer.Text != "")
                content.Add(new JObject { ["type"] = "text", ["text"] = answer.Text });
            if (answer.Picture is { } picture)
                content.Add(new JObject { ["type"] = "image", ["data"] = Convert.ToBase64String(picture), ["mimeType"] = picture[0] == 0x89 ? "image/png" : "image/jpeg" });
            return new JObject { ["content"] = content, ["isError"] = answer.IsError };
        }

        public void Dispose() => listener.Close();
    }
}
