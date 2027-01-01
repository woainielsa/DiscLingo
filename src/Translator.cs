using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using System.Web.Script.Serialization;

internal sealed class TranslationCache
{
    // Store the source digest rather than a second copy of the original script.
    sealed class Record
    {
        public string Hash { get; set; }
        public string Text { get; set; }
    }

    public readonly Dictionary<string, string> Values = new Dictionary<string, string>(StringComparer.Ordinal);
    public readonly string FileName;
    readonly JavaScriptSerializer json = new JavaScriptSerializer();
    readonly Dictionary<string, string> sources = new Dictionary<string, string>();

    public TranslationCache(TranslationPlan plan, Options options)
    {
        string scope = "manual";
        if (options.Local) scope = LocalModel.Identity();
        else if (!string.IsNullOrWhiteSpace(options.Model))
            scope = AiClient.BaseUri(options.Endpoint).AbsoluteUri + "\n" + options.Model.Trim();
        FileName = Path.Combine(plan.Game.WorkFolder, Storage.Sha256(scope).Substring(0, 24) + ".jsonl");
        foreach (Passage item in plan.Unique) sources[Storage.Sha256(item.Source)] = item.Source;
        Load();
    }

    void Load()
    {
        Values.Clear();
        if (!File.Exists(FileName)) return;
        foreach (string line in File.ReadLines(FileName, Encoding.UTF8))
        {
            if (string.IsNullOrWhiteSpace(line) || line.Length > 32768) continue;
            Record entry;
            try { entry = json.Deserialize<Record>(line); }
            catch (ArgumentException) { continue; }
            catch (InvalidOperationException) { continue; }
            string source;
            if (entry == null || entry.Hash == null || !sources.TryGetValue(entry.Hash, out source)) continue;
            if (string.IsNullOrEmpty(entry.Text)) Values.Remove(source);
            else
            {
                try { Values[source] = Script.Validate(entry.Text); }
                catch (InvalidDataException) { continue; }
            }
        }
    }

    public IDisposable Lock()
    {
        Directory.CreateDirectory(Path.GetDirectoryName(FileName));
        FileStream hold;
        try { hold = File.Open(FileName + ".lock", FileMode.OpenOrCreate, FileAccess.Write, FileShare.None); }
        catch (IOException) { throw new IOException("当前游戏的翻译缓存正被占用。请关闭其他翻译任务后重试。"); }
        try
        {
            Load();
            return hold;
        }
        catch { hold.Dispose(); throw; }
    }

    public void Save(string[] originals, string[] answers)
    {
        var lines = new StringBuilder();
        for (int i = 0; i < originals.Length; i++)
        {
            string text = string.IsNullOrEmpty(answers[i]) ? "" : Script.Validate(answers[i]);
            lines.Append('\n').Append(json.Serialize(new Record { Hash = Storage.Sha256(originals[i]), Text = text }));
        }
        // Leading newlines isolate any torn final record after an interrupted write.
        File.AppendAllText(FileName, lines.ToString(), new UTF8Encoding(false));
        for (int i = 0; i < originals.Length; i++)
        {
            if (string.IsNullOrEmpty(answers[i])) Values.Remove(originals[i]);
            else Values[originals[i]] = answers[i].Trim();
        }
    }
}

internal static class Translator
{
    public static List<Passage> Pending(TranslationPlan plan, TranslationCache cache, bool preview)
    {
        var items = plan.Unique.Where(p => !cache.Values.ContainsKey(p.Source));
        return (preview ? items.Take(3) : items).ToList();
    }

    public static async Task Translate(List<Passage> confirmed, TranslationCache cache,
        Options options, string key, IProgress<string> progress, CancellationToken cancel)
    {
        if (confirmed.Count == 0) return;
        using (var server = new LocalModel())
        {
            Options connection = options.Local ? await server.Start(options.Single, progress, cancel) : options;
            using (var client = new AiClient(connection, options.Local ? "" : key))
                await TranslateWith(client, confirmed, cache, options.Single, progress, cancel);
        }
    }

    static async Task TranslateWith(AiClient client, List<Passage> confirmed, TranslationCache cache,
        bool single, IProgress<string> progress, CancellationToken cancel)
    {
        int done = 0;
        int batch = single ? 1 : AiClient.BatchSize;
        while (done < confirmed.Count)
        {
            cancel.ThrowIfCancellationRequested();
            string[] input = confirmed.Skip(done).Take(batch).Select(p => p.Source).ToArray();
            progress.Report("正在翻译  " + done + " / " + confirmed.Count + "   ·   " + confirmed[done].Location);
            string[] output;
            try { output = await client.Translate(input, cancel); }
            catch (InvalidDataException e) { throw new InvalidDataException(confirmed[done].Location + "  " + e.Message); }
            cancel.ThrowIfCancellationRequested();
            cache.Save(input, output);
            done += input.Length;
        }
        progress.Report("已保存 " + done + " 段译文。");
    }

    static void Copy(string from, string to, CancellationToken cancel)
    {
        using (var input = File.OpenRead(from))
        using (var output = new FileStream(to, FileMode.CreateNew, FileAccess.Write, FileShare.None))
        {
            var buffer = new byte[128 * 1024];
            int count;
            while ((count = input.Read(buffer, 0, buffer.Length)) > 0)
            {
                cancel.ThrowIfCancellationRequested();
                output.Write(buffer, 0, count);
            }
        }
        File.SetLastWriteTimeUtc(to, File.GetLastWriteTimeUtc(from));
    }

    public static string Export(TranslationPlan plan, TranslationCache cache, int mode, IProgress<string> progress, CancellationToken cancel)
    {
        if (plan.Scripts.Count == 0) throw new InvalidDataException("未识别到可翻译的剧本。");
        if (plan.Game.Translated || Storage.Inside(plan.Game.Root, Storage.Translations) ||
            String.Equals(plan.Game.Root, Storage.Normalize(Storage.Translations), StringComparison.OrdinalIgnoreCase))
            throw new InvalidDataException("请选择原版目录作为来源。");
        var rendered = new Dictionary<string, byte[]>(StringComparer.OrdinalIgnoreCase);
        var scripts = plan.Scripts.ToDictionary(s => s.Name, StringComparer.OrdinalIgnoreCase);
        progress.Report("正在校验译文、行数和输出编码…");
        foreach (Script script in plan.Scripts)
        {
            cancel.ThrowIfCancellationRequested();
            rendered.Add(script.Name, script.Render(cache.Values, mode));
        }

        string name = DateTime.Now.ToString("yyyyMMdd-HHmmss") + "-" + Guid.NewGuid().ToString("N").Substring(0, 8);
        string target = Path.Combine(Storage.Translations, plan.Game.Id, name);
        Storage.Stage(target, staging => {
            int count = 0;
            Action<string> copyFolder = folder => Directory.CreateDirectory(
                Storage.Child(staging, Storage.Relative(plan.Game.Root, folder)));
            foreach (string path in Storage.Files(plan.Game.Root, cancel, copyFolder))
            {
                string relative = Storage.Relative(plan.Game.Root, path);
                // Let Ren'Py recompile only the source files actually translated.
                if (relative.EndsWith(".rpyc", StringComparison.OrdinalIgnoreCase) &&
                    scripts.ContainsKey(Path.ChangeExtension(relative, ".rpy"))) continue;
                string dest = Storage.Child(staging, relative);
                if (++count % 100 == 1) progress.Report("正在生成独立副本  ·  已处理 " + (count - 1) + " 个文件");
                Script script;
                if (!scripts.TryGetValue(relative, out script))
                {
                    Copy(path, dest, cancel);
                    continue;
                }
                using (var file = File.OpenRead(path))
                    if (script.Hash != Storage.HashStream(file, cancel))
                        throw new InvalidDataException(relative + " 已更改，请重新扫描后生成。");
                File.WriteAllBytes(dest, rendered[relative]);
                rendered.Remove(relative);
            }
            if (rendered.Count > 0) throw new InvalidDataException("部分剧本已移动，请重新扫描。");
            Directory.CreateDirectory(Path.Combine(staging, "Save"));
            cancel.ThrowIfCancellationRequested();
        });
        Storage.WriteText(Path.Combine(plan.Game.WorkFolder, "active.txt"), name);
        return target;
    }
}
