using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Sockets;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using System.Web.Script.Serialization;

internal static partial class DiscLingoTests
{
    // One ephemeral loopback listener, no URL reservations or external model required.
    sealed class Fixture : IDisposable
    {
        readonly TcpListener listener = new TcpListener(IPAddress.Loopback, 0);
        public readonly string Url;
        public readonly List<string> Requests = new List<string>();

        public Fixture()
        {
            listener.Start();
            Url = "http://127.0.0.1:" + ((IPEndPoint)listener.LocalEndpoint).Port + "/v1";
        }

        public void Dispose() { listener.Stop(); }

        public async Task Respond(int status, string body)
        {
            using (var tcp = await listener.AcceptTcpClientAsync())
            using (var stream = tcp.GetStream())
            {
                string header = "";
                var one = new byte[1];
                while (!header.EndsWith("\r\n\r\n", StringComparison.Ordinal))
                {
                    if (await stream.ReadAsync(one, 0, 1) == 0 || header.Length > 16384) throw new IOException("Missing headers");
                    header += (char)one[0];
                }
                int length = 0;
                foreach (string line in header.Split('\n'))
                    if (line.StartsWith("Content-Length:", StringComparison.OrdinalIgnoreCase))
                        length = int.Parse(line.Substring(line.IndexOf(':') + 1));
                if (header.IndexOf("100-continue", StringComparison.OrdinalIgnoreCase) >= 0)
                {
                    var ack = Encoding.ASCII.GetBytes("HTTP/1.1 100 Continue\r\n\r\n");
                    await stream.WriteAsync(ack, 0, ack.Length);
                }
                byte[] payload = new byte[length];
                for (int offset = 0; offset < payload.Length; )
                {
                    int n = await stream.ReadAsync(payload, offset, length - offset);
                    if (n == 0) throw new IOException("Incomplete body");
                    offset += n;
                }
                Requests.Add(header + Encoding.UTF8.GetString(payload));
                byte[] content = Encoding.UTF8.GetBytes(body);
                string headers = "HTTP/1.1 " + status + " Test\r\nContent-Length: " + content.Length +
                    "\r\nContent-Type: application/json; charset=utf-8\r\nConnection: close\r\n\r\n";
                byte[] reply = Encoding.ASCII.GetBytes(headers).Concat(content).ToArray();
                await stream.WriteAsync(reply, 0, reply.Length);
            }
        }

        public Task Complete(string text)
        {
            return Respond(200, new JavaScriptSerializer().Serialize(new {
                choices = new[] { new { message = new { content = text }, finish_reason = "stop" } }
            }));
        }
    }

    static async Task Service()
    {
        Check(AiClient.BaseUri("https://example.org/v1/chat/completions").AbsoluteUri == "https://example.org/v1/", "endpoint normalization");
        foreach (string bad in new[] { "ftp://example.org/v1", "http://example.org/v1", "https://user:pw@example.org/v1",
            "https://example.org?key=unused", "https://example.org/v1#hash", "http://localhost.example.org/v1" })
            Throws<InvalidDataException>(() => AiClient.BaseUri(bad), "invalid endpoint");
        foreach (string bad in new[] { "[]", "unstructured", "[{\"id\":1,\"text\":\"错位\"}]",
            "[{\"id\":0,\"text\":\"[jump]\"}]", "[{\"id\":0,\"text\":\"a\"},{\"id\":0,\"text\":\"b\"}]" })
            Throws<InvalidDataException>(() => AiClient.DecodeBatch(bad, bad.Contains("},{") ? 2 : 1), "malformed translation");
        using (var server = new Fixture())
        {
            var settings = new Options { Endpoint = server.Url, Model = "demo-chat" };
            const string mockKey = "fixture-only";
            using (var client = new AiClient(settings, mockKey))
            {
                Task response = server.Respond(200, "{\"data\":[{\"id\":\"demo-chat\"}]}");
                Check((await client.Models(Token)).Single() == settings.Model, "model list");
                await response;
                string data = "[{\"id\":1,\"text\":\"晚上好\"},{\"id\":0,\"text\":\"早上好\"}]";
                Task first = server.Respond(429, "{}");
                Task<string[]> batch = client.Translate(new[] { "Good morning", "Good evening" }, Token);
                await first;
                var retry = server.Complete(data);
                Check((await batch).SequenceEqual(new[] { "早上好", "晚上好" }), "retry and reordered IDs");
                await retry;
                Check(server.Requests[0].StartsWith("GET /v1/models ") && server.Requests[1].StartsWith("POST /v1/chat/completions "), "request paths");
                Check(server.Requests[1].Contains("Authorization: Bearer " + mockKey), "authorization sent");
                Check(server.Requests[1].Contains("Good evening") && !server.Requests[1].Contains(Storage.Home), "only selected dialogue");
                Task error = server.Respond(401, "private answer");
                try
                {
                    await client.Translate(new[] { "test" }, Token);
                    throw new Exception("401 accepted");
                }
                catch (InvalidDataException ex)
                {
                    Check(ex.Message.Contains("401") && !ex.Message.Contains("private answer") && !ex.Message.Contains(mockKey), "redacted service error");
                }
                await error;
                try
                {
                    await client.Translate(new[] { "test" }, new CancellationToken(true));
                    throw new Exception("cancellation ignored");
                }
                catch (OperationCanceledException) { Check(server.Requests.Count == 4, "cancel before network"); }
            }
            settings.Single = true;
            using (var client = new AiClient(settings, ""))
            {
                Task single = server.Complete("晚安。");
                var result = await client.Translate(new[] { "おやすみ。" }, Token);
                await single;
                Check(result.Single() == "晚安。" && !server.Requests.Last().Contains("Authorization:"), "single mode without key");
            }
            settings.Save();
            Check(Options.Load().Single && !File.ReadAllText(Path.Combine(Storage.Home, "DiscLingo.local.json")).Contains(mockKey), "key excluded from settings");
        }
    }
}
