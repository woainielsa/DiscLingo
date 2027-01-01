using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading;
using System.Threading.Tasks;

internal static partial class DiscLingoTests
{
    sealed class Log : IProgress<string> { public void Report(string text) { } }
    static readonly Log Progress = new Log();
    static readonly CancellationToken Token = CancellationToken.None;
    static readonly string Root = Path.Combine(Storage.Home, "samples");
    static int checks;

    static void Check(bool condition, string message)
    {
        if (!condition) throw new Exception(message);
        checks++;
    }

    static void Throws<T>(Action action, string message) where T : Exception
    {
        try { action(); }
        catch (T) { checks++; return; }
        throw new Exception("Expected " + typeof(T).Name + " - " + message);
    }

    static string Dir(string name)
    {
        return Directory.CreateDirectory(Path.Combine(Root, name)).FullName;
    }

    [STAThread]
    static int Main()
    {
        try
        {
            Directory.CreateDirectory(Root);
            Discs();
            Console.WriteLine("PASS  Optical discs, paths and executable selection");
            Scripts();
            Console.WriteLine("PASS  Encoding, dialogue detection, labels, markup and row budgets");
            CacheAndExport();
            Console.WriteLine("PASS  Interrupted work, edits, source changes and separate copies");
            Service().GetAwaiter().GetResult();
            Console.WriteLine("PASS  Local HTTP model, batch validation, retry and cancellation");
            Console.WriteLine("All " + checks + " checks passed.");
            return 0;
        }
        catch (Exception ex)
        {
            Console.Error.WriteLine("FAIL " + ex.GetType().Name + " " + ex.Message);
            Console.Error.WriteLine(ex.StackTrace);
            return 1;
        }
    }

    static void Put(byte[] image, int start, byte[] data)
    {
        Buffer.BlockCopy(data, 0, image, start, data.Length);
    }

    // Minimal ISO directory records created entirely from test data.
    static byte[] TestImage(int stride, int offset, int first, string file, byte[] payload, bool joliet)
    {
        byte[] image = new byte[(first + 24 + payload.Length / 2048) * stride];
        int descriptor = (first + 16) * stride + offset;
        Put(image, descriptor, Encoding.ASCII.GetBytes("XCD001"));
        image[descriptor] = joliet ? (byte)2 : (byte)1;
        if (joliet) Put(image, descriptor + 88, Encoding.ASCII.GetBytes("%/E"));
        Put(image, descriptor + 128, BitConverter.GetBytes((ushort)2048));
        image[descriptor + 156] = 34;
        image[descriptor + 158] = 20;
        image[descriptor + 181] = 2;
        Put(image, descriptor + 166, BitConverter.GetBytes(2048));
        Put(image, descriptor + stride, Encoding.ASCII.GetBytes("XCD001"));
        image[descriptor + stride] = 255;
        int entry = (first + 20) * stride + offset;
        var name = (joliet ? Encoding.BigEndianUnicode : Encoding.ASCII).GetBytes(file + ";1");
        image[entry] = (byte)(34 + name.Length);
        image[entry + 2] = 22;
        Put(image, entry + 10, BitConverter.GetBytes(payload.Length));
        image[entry + 32] = (byte)name.Length;
        Put(image, entry + 33, name);
        for (int i = 0; i < payload.Length; i++)
            image[(first + 22 + i / 2048) * stride + offset + i % 2048] = payload[i];
        return image;
    }

    static byte[] DummyPe()
    {
        // Header-only fixture for candidate selection. Never executed.
        byte[] data = new byte[142111];
        new Random(7).NextBytes(data);
        Array.Clear(data, 0, 512);
        data[0] = 0x4d;
        data[1] = 0x5a;
        data[60] = 128;
        data[128] = 0x50;
        data[129] = 0x45;
        data[132] = 0x4c;
        data[133] = 1;
        data[220] = 2;
        return data;
    }

    static void Discs()
    {
        var payload = DummyPe();
        foreach (string mode in new[] { "MODE1/2048", "MODE1/2352", "MODE2/2352", "MODE2/2336" })
        {
            int stride = int.Parse(mode.Split('/')[1]);
            int offset = stride == 2048 ? 0 : stride == 2336 ? 8 : mode == "MODE1/2352" ? 16 : 24;
            string folder = Dir(mode.Replace('/', '_'));
            string bin = Path.Combine(folder, "track 01.bin");
            string cue = Path.Combine(folder, "sample.cue");
            byte[] image = TestImage(stride, offset, 0, "PLAY.EXE", payload, false);
            File.WriteAllBytes(bin, image);
            File.WriteAllText(cue, "FILE \"track 01.bin\" BINARY\r\n  TRACK 01 " + mode +
                "\r\n   INDEX 01 00:00:00\r\n  TRACK 02 AUDIO\r\n    INDEX 01 00:01:00\r\n", Encoding.UTF8);
            foreach (var selection in new[] { new[] { cue, bin }, new[] { bin }, new[] { cue }, new[] { folder } })
            {
                Track track = Track.Open(selection);
                string copy = Dir(Guid.NewGuid().ToString("N"));
                using (var stream = new MemoryStream(image)) new DiscReader(stream, track, Token).Extract(copy);
                Check(File.ReadAllBytes(Path.Combine(copy, "PLAY.EXE")).SequenceEqual(payload), mode + " extraction");
            }
            GameSource source = GameSource.Resolve(new[] { bin, cue }, Progress, Token);
            Check(Directory.Exists(Path.Combine(source.Root, "Save")), "local Save created");
            string game = Path.Combine(source.Root, "PLAY.EXE");
            File.WriteAllBytes(Path.Combine(source.Root, "setup.exe"), payload);
            File.WriteAllText(Path.Combine(source.Root, "broken.exe"), "not a game");
            var files = Player.FindGames(source.Root, Token);
            Check(files.Count == 2 && Player.Choose(null, source, files) == game, "single game chosen over setup");
            Check(Player.LaunchInfo(game, false, new Options { Native = true }).WorkingDirectory == source.Root, "working directory");
            Check(source.Root == GameSource.Resolve(new[] { cue }, Progress, Token).Root, "reuse imported image");
            Throws<InvalidDataException>(() => Track.Open(new[] { cue, "other.bin" }), "wrong BIN");
        }
        string mixed = Dir("日本語 テスト");
        byte[] joliet = TestImage(2352, 16, 2, "旅行.txt", Encoding.UTF8.GetBytes("sample"), true);
        File.WriteAllBytes(Path.Combine(mixed, "日本語.bin"), joliet);
        string index = Path.Combine(mixed, "track.cue");
        File.WriteAllText(index, "FILE \"日本語.bin\" BINARY\nTRACK 01 AUDIO\nINDEX 01 00:00:00\n" +
            "TRACK 02 MODE1/2352\nINDEX 01 00:00:02\n", Script.CodePage(932));
        var gameWithOffset = GameSource.Resolve(new[] { index }, Progress, Token);
        Check(File.ReadAllText(Path.Combine(gameWithOffset.Root, "旅行.txt")) == "sample", "Joliet with offset and audio");
        string iso = Path.Combine(Dir("iso"), "one.iso");
        File.WriteAllBytes(iso, TestImage(2048, 0, 0, "DATA.TXT", new byte[] { 17 }, false));
        var plain = GameSource.Resolve(new[] { iso }, Progress, Token);
        Check(File.ReadAllBytes(Path.Combine(plain.Root, "DATA.TXT"))[0] == 17, "ISO input");
        string invalid = Path.Combine(Dir("invalid"), "damaged.iso");
        File.WriteAllBytes(invalid, new byte[1024]);
        Throws<InvalidDataException>(() => GameSource.Resolve(new[] { invalid }, Progress, Token), "short image");
        Check(!Directory.EnumerateDirectories(Storage.Library, ".import-*").Any(), "failed import cleaned");
        foreach (string name in new[] { "..", "CON", "foo/bar", "..\\outside", "x:y" })
        {
            byte[] image = TestImage(2048, 0, 0, name, new byte[] { 0 }, false);
            Throws<InvalidDataException>(() => new DiscReader(new MemoryStream(image), new Track(), Token).Extract(Dir("bad")), "invalid name");
        }
        Throws<InvalidDataException>(() => Storage.Child(mixed, "..\\outside"), "profile escape");
        Throws<InvalidDataException>(() => GameSource.Folder(Storage.Home), "launcher as source");
        Throws<OperationCanceledException>(() => GameSource.Resolve(new[] { iso }, Progress, new CancellationToken(true)), "cancel reading");
    }

    static void Scripts()
    {
        string sce = "MessDisp1\r\n　駅は\r\n近いです。\r\n//\r\nComSelect\r\n　はい\r\nいいえ\r\n//\r\nbranch_a\r\nbranch_b\r\nMessDisp2\r\n・・・\r\n//\r\n\x1a";
        var doc = Script.Read("test.sce", Script.CodePage(932).GetBytes(sce));
        Check(doc.Original.CodePage == 932 && doc.Passages.Count == 3, "Shift-JIS and choice count");
        Check(doc.Passages[0].Source == "駅は近いです。", "multi-row joining");
        var table = new Dictionary<string, string> { { "駅は近いです。", "车站很近。" }, { "はい", "是" }, { "いいえ", "否" } };
        string result = Script.CodePage(936).GetString(doc.Render(table, 0));
        Check(result.Contains("　车站很\r\n近。") && result.Contains("　是\r\n否\r\n//\r\nbranch_a\r\nbranch_b"), "split and branches");
        Check(result.EndsWith("···\r\n//\r\n\x1a") && result.Count(c => c == '\n') == sce.Count(c => c == '\n'), "line structure and punctuation");
        Throws<InvalidDataException>(() => doc.Render(table, 1), "incompatible original encoding");
        table["はい"] = new string('中', 32);
        Throws<InvalidDataException>(() => doc.Render(table, 0), "long choice");
        table["はい"] = "是";
        table["駅は近いです。"] = new string('中', 70);
        Throws<InvalidDataException>(() => doc.Render(table, 0), "long message");
        Check(Script.Read("empty.sce", Encoding.UTF8.GetBytes("MessDisp1\n未完成")) == null, "unterminated message");
        string ks = "; comment\r\n*start\n@image storage=x\n[iscript]\ncode\n[endscript]\n@macro name=demo\nmacro\n@endmacro\n" +
            "[ignore]\nhidden\n[endignore]\n[if exp='yes']\n  こんにちは。[r][p] \n[endif]\n[font]内側\n%name\n";
        foreach (Encoding codec in new Encoding[] { Encoding.UTF8, Encoding.Unicode, Encoding.BigEndianUnicode, new UTF8Encoding(false) })
        {
            byte[] input = codec.GetPreamble().Concat(codec.GetBytes(ks)).ToArray();
            var script = Script.Read("data.ks", input);
            Check(script.Passages.Count == 1 && script.Passages[0].Source == "こんにちは。", "markup filtering");
            byte[] output = script.Render(new Dictionary<string, string> { { "こんにちは。", "你好。" } }, 0);
            Check(codec.GetPreamble().Concat(codec.GetBytes(ks.Replace("こんにちは。", "你好。"))).SequenceEqual(output), "BOM and original markup");
        }
        string ren = "define name = \"name\"\nlabel start:\n    voice \"clip.ogg\"\n    m \"晴れたね。\" # comment\n" +
            "    \"Hello [player]\"\n    python:\n        \"code\"\n    menu:\n        \"旅行\":\n            jump route\n    return \"route\"\n";
        var renpy = Script.Read("main.rpy", Encoding.UTF8.GetBytes(ren));
        Check(renpy.Passages.Count == 2, "simple dialogue and menu only");
        var map = new Dictionary<string, string> { { "晴れたね。", "天气放晴了。" }, { "旅行", "去旅行" } };
        Check(Encoding.UTF8.GetString(renpy.Render(map, 0)) == ren.Replace("晴れたね。", "天气放晴了。").Replace("旅行", "去旅行"), "Ren'Py syntax");
        map["旅行"] = "test\"";
        Throws<InvalidDataException>(() => renpy.Render(map, 0), "unescaped quote");
        foreach (string bad in new[] { "", "x\ny", "[jump]", "a{b}", "text\\end", "@wait", "//", "\x1a", "x\u2028y" })
            Throws<InvalidDataException>(() => Script.Validate(bad), "control tokens");
        Check(Script.Read("binary.ks", new byte[] { 0, 0x81, 0, 0x31 }) == null, "binary scripts");
    }

    static void CacheAndExport()
    {
        string folder = Dir("Story");
        string script = Path.Combine(folder, "hello.ks");
        const string source = "あさ[p]\nあさ[r]\nひる[p]\n";
        File.WriteAllText(script, source);
        File.WriteAllText(Path.Combine(folder, "asset.txt"), "preserve");
        Directory.CreateDirectory(Path.Combine(folder, "empty"));
        File.WriteAllText(Path.Combine(folder, "scene.rpy"), "label start:\n    \"あさ\"\n");
        File.WriteAllText(Path.Combine(folder, "scene.rpyc"), "old compiled scene");
        File.WriteAllText(Path.Combine(folder, "other.rpyc"), "other compiled scene");
        File.WriteAllText(Path.Combine(Dir("Story\\tl"), "skip.rpy"), "label x:\n    \"skip\"\n");
        var game = GameSource.Folder(folder);
        var plan = TranslationPlan.Scan(game, Progress, Token);
        Check(plan.Total == 4 && plan.Unique.Count == 2 && plan.Skipped == 1, "deduplication");
        var opt = new Options { Model = "sample" };
        var cache = new TranslationCache(plan, opt);
        using (cache.Lock())
        {
            cache.Save(new[] { "あさ" }, new[] { "早" });
            Throws<IOException>(() => new TranslationCache(plan, opt).Lock(), "concurrent write");
        }
        File.AppendAllText(cache.FileName, "\n{\"Hash\":", Encoding.UTF8);
        cache = new TranslationCache(plan, opt);
        Check(Translator.Pending(plan, cache, true).Single().Source == "ひる", "resume after interrupted write");
        Check(new TranslationCache(plan, new Options { Model = "other" }).Values.Count == 0, "per-model cache");
        using (cache.Lock())
        {
            cache.Save(new[] { "あさ", "ひる" }, new[] { "早晨", "中午" });
            cache.Save(new[] { "ひる" }, new[] { "" });
        }
        using (cache.Lock()) Check(!cache.Values.ContainsKey("ひる"), "clear answer");
        using (cache.Lock()) cache.Save(new[] { "ひる" }, new[] { "正午" });
        string path = Translator.Export(plan, cache, 0, Progress, Token);
        Check(game.LatestTranslation().Root == path, "active translation");
        Check(File.ReadAllText(script) == source && File.ReadAllText(Path.Combine(path, "hello.ks")) == "早晨[p]\n早晨[r]\n正午[p]\n", "original intact");
        Check(File.ReadAllText(Path.Combine(path, "asset.txt")) == "preserve", "copied assets");
        Check(Directory.Exists(Path.Combine(path, "empty")), "preserve empty directories");
        Check(!File.Exists(Path.Combine(path, "scene.rpyc")) && File.Exists(Path.Combine(path, "other.rpyc")), "skip only stale companion files");
        Check(File.Exists(Path.Combine(folder, "scene.rpyc")), "preserve original compiled script");
        Throws<InvalidDataException>(() => TranslationPlan.Scan(game.LatestTranslation(), Progress, Token), "no recursive copy");
        string second = Translator.Export(plan, cache, 0, Progress, Token);
        Check(second != path && Directory.Exists(path) && game.LatestTranslation().Root == second, "preserve past translations");
        File.AppendAllText(script, "changed");
        Throws<InvalidDataException>(() => Translator.Export(plan, cache, 0, Progress, Token), "changed file");
        Check(game.LatestTranslation().Root == second, "previous copy still active");
        Throws<OperationCanceledException>(() => Translator.Export(plan, cache, 0, Progress, new CancellationToken(true)), "cancel export");
    }
}
