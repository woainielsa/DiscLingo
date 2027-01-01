using System;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Sockets;
using System.Threading;
using System.Threading.Tasks;

// Optional portable llama.cpp installation. The server exists only for the
// current translation job, listens on loopback and never receives a cloud key.
internal sealed class LocalModel : IDisposable
{
    static readonly string Folder = Path.Combine(Storage.Home, "LocalAI");
    static readonly string Server = Path.Combine(Folder, "llama-server.exe");
    Process child;

    public static FileInfo Find()
    {
        if (!File.Exists(Server)) return null;
        var files = Directory.EnumerateFiles(Folder, "*.gguf").Take(2).ToArray();
        return files.Length == 1 ? new FileInfo(files[0]) : null;
    }

    public static FileInfo RequireModel()
    {
        var model = Find();
        if (model == null)
            throw new InvalidDataException("请在启动器旁的 LocalAI 文件夹中放入 llama-server.exe、配套 DLL 和一个 GGUF 模型文件。");
        return model;
    }

    public static string Identity()
    {
        var file = RequireModel();
        return "gguf\n" + file.Name + "\n" + file.Length + "\n" + file.LastWriteTimeUtc.Ticks;
    }

    static int FreePort()
    {
        var probe = new TcpListener(IPAddress.Loopback, 0);
        probe.Start();
        try { return ((IPEndPoint)probe.LocalEndpoint).Port; }
        finally { probe.Stop(); }
    }

    public async Task<Options> Start(bool single, IProgress<string> progress, CancellationToken cancel)
    {
        cancel.ThrowIfCancellationRequested();
        var model = RequireModel();
        progress.Report("正在加载本机模型  ·  " + model.Name);
        int port = FreePort();
        var session = new Options {
            Model = "disclingo-" + Guid.NewGuid().ToString("N"),
            Endpoint = "http://127.0.0.1:" + port + "/v1",
            Single = single
        };
        child = Process.Start(new ProcessStartInfo {
            FileName = Server, WorkingDirectory = Folder, UseShellExecute = false, CreateNoWindow = true,
            Arguments = "-m \"" + model.Name + "\" --host 127.0.0.1 --port " + port +
                " --alias " + session.Model + " -c 8192 -np 1 --no-ui --log-disable"
        });
        var watch = Stopwatch.StartNew();
        using (var client = new AiClient(session, ""))
        {
            while (watch.Elapsed < TimeSpan.FromMinutes(3))
            {
                await Task.Delay(350, cancel);
                if (child == null || child.HasExited)
                    throw new InvalidDataException("本机模型启动失败。请检查 llama.cpp 版本、模型文件及可用内存。");
                try
                {
                    var ids = await client.Models(cancel);
                    if (!child.HasExited && ids.Contains(session.Model)) return session;
                }
                catch (InvalidDataException) { } // A loading server may return 503.
            }
        }
        throw new InvalidDataException("本机模型加载超时。请检查服务是否支持 --alias 和 /v1/models。");
    }

    public void Dispose()
    {
        if (child == null) return;
        try
        {
            if (!child.HasExited)
            {
                child.Kill();
                child.WaitForExit(5000);
            }
        }
        catch (InvalidOperationException) { }
        finally { child.Dispose(); }
    }
}
