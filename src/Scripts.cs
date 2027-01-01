using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;

// Only the editable span of a recognized dialogue is ever sent for translation.
// Row numbers refer to the unmodified source, even for multi-line messages.
internal sealed class Passage
{
    public string Source;
    public int[] Rows;
    public string Prefix;
    public string Suffix;
    public bool Wrap;
    public string Location;
}

internal sealed class Script
{
    public string Name;
    public string Hash;
    public Encoding Original;
    public readonly List<Passage> Passages = new List<Passage>();
    string[] parts;
    string extension;
    readonly HashSet<int> messageRows = new HashSet<int>();

    static readonly Regex SceCommand = new Regex(@"^(MessDisp[123]|ComSelect)$");
    static readonly Regex KagEnd = new Regex(@"(?:\[(?:p|r|l|cm|ct|s|e)\]\s*)+$", RegexOptions.IgnoreCase);
    static readonly Regex KagBlocks = new Regex(@"(?:@|\[)(endmacro|macro|endscript|iscript|ignore|endignore|html|endhtml)(?=[\s\]]|$)", RegexOptions.IgnoreCase);
    static readonly Regex RenLine = new Regex(@"^(\s*(?:[A-Za-z_]\w*\s+)?"")([^""\\]+)(""[ \t]*:?[ \t]*(?:#.*)?)$");
    static readonly Regex Text = new Regex(@"\p{L}");
    static readonly Regex Control = new Regex(@"[\p{Cc}\p{Cf}\p{Zl}\p{Zp}\uFFFD\\\[\]{}]|%[a-zA-Z0-9(]|//|^[*@;$#]|<[^>]*>");

    public static bool Supported(string file)
    {
        string ext = Path.GetExtension(file).ToLowerInvariant();
        return ext == ".sce" || ext == ".ks" || ext == ".rpy";
    }

    internal static Encoding CodePage(int id)
    {
        return Encoding.GetEncoding(id, EncoderFallback.ExceptionFallback, DecoderFallback.ExceptionFallback);
    }

    static string Decode(byte[] data, out Encoding encoding)
    {
        foreach (Encoding bom in new Encoding[] {
            new UTF8Encoding(true, true), new UnicodeEncoding(false, true, true), new UnicodeEncoding(true, true, true)
        })
        {
            int length = bom.GetPreamble().Length;
            if (data.Take(length).SequenceEqual(bom.GetPreamble()))
            {
                encoding = bom;
                return bom.GetString(data, length, data.Length - length);
            }
        }
        encoding = new UTF8Encoding(false, true);
        try { return encoding.GetString(data); }
        catch (DecoderFallbackException)
        {
            encoding = CodePage(932);
            return encoding.GetString(data);
        }
    }

    public static Script Read(string relative, byte[] data)
    {
        var doc = new Script { Name = relative, extension = Path.GetExtension(relative).ToLowerInvariant() };
        string input;
        try { input = Decode(data, out doc.Original); }
        catch (DecoderFallbackException) { return null; }
        if (input.Any(c => char.IsControl(c) && "\r\n\t\x1a".IndexOf(c) < 0)) return null;
        if (input.Count(c => c == '\n' || c == '\r') > 400000) return null;
        doc.parts = Regex.Split(input, "(\r\n|\r|\n)");
        if (doc.extension == ".sce") doc.ReadSce();
        if (doc.extension == ".ks") doc.ReadKag();
        if (doc.extension == ".rpy") doc.ReadRenPy();
        if (doc.Passages.Count == 0) return null;
        using (var stream = new MemoryStream(data))
            doc.Hash = Storage.HashStream(stream, CancellationToken.None);
        return doc;
    }

    int Count { get { return (parts.Length + 1) / 2; } }
    string Line(int row) { return parts[2 * row]; }

    void Add(int[] rows, string body, string prefix, string suffix, bool wrap)
    {
        if (body.Length == 0 || body.Length > 1000 || !Text.IsMatch(body) || Control.IsMatch(body.Trim())) return;
        Passages.Add(new Passage {
            Source = body, Rows = rows, Prefix = prefix, Suffix = suffix, Wrap = wrap,
            Location = Name + "  ·  " + (rows[0] + 1)
        });
    }

    void ReadSce()
    {
        for (int i = 0; i < Count; i++)
        {
            string command = Line(i).Trim();
            if (!SceCommand.IsMatch(command)) continue;
            var rows = new List<int>();
            int end = i + 1;
            for (; end < Count && end - i <= 32; end++)
            {
                string row = Line(end).Trim();
                if (row == "//" || SceCommand.IsMatch(row)) break;
                if (row.Length != 0) rows.Add(end);
            }
            if (end >= Count || Line(end).Trim() != "//" || rows.Count == 0) continue;
            foreach (int row in rows) messageRows.Add(row);
            if (command == "ComSelect")
            {
                foreach (int row in rows)
                {
                    string raw = Line(row);
                    Add(new[] { row }, raw.Trim(), raw.Substring(0, raw.Length - raw.TrimStart().Length),
                        raw.Substring(raw.TrimEnd().Length), false);
                }
            }
            else
            {
                string body = string.Concat(rows.Select(r => Line(r).Trim()));
                Add(rows.ToArray(), body, "", "", true);
            }
            i = end;
        }
    }

    void ReadKag()
    {
        int blocked = 0;
        bool multilineTag = false;
        for (int i = 0; i < Count; i++)
        {
            string raw = Line(i);
            string row = raw.Trim();
            if (row.Length == 0 || row.Length > 4096 || row.StartsWith(";") || row.StartsWith("*")) continue;
            MatchCollection tags = KagBlocks.Matches(row);
            if (tags.Count > 0)
            {
                foreach (Match tag in tags)
                {
                    if (tag.Groups[1].Value.StartsWith("end", StringComparison.OrdinalIgnoreCase))
                        blocked = Math.Max(0, blocked - 1);
                    else blocked++;
                }
                continue;
            }
            if (blocked > 0 || row.StartsWith("@")) continue;
            if (multilineTag)
            {
                if (row.Contains("]")) multilineTag = false;
                continue;
            }
            if (row.LastIndexOf('[') > row.LastIndexOf(']')) multilineTag = true;
            if (multilineTag || row.StartsWith("[") || row.StartsWith("//")) continue;
            string body = KagEnd.Replace(row, "").TrimEnd();
            int from = raw.Length - raw.TrimStart().Length;
            Add(new[] { i }, body, raw.Substring(0, from), raw.Substring(from + body.Length), false);
        }
    }

    void ReadRenPy()
    {
        bool label = false;
        int skipIndent = -1;
        bool tripleQuote = false;
        for (int i = 0; i < Count; i++)
        {
            string raw = Line(i);
            string row = raw.TrimStart();
            int indent = raw.Length - row.Length;
            if (row.Length == 0 || row.StartsWith("#")) continue;
            int triples = Regex.Matches(row, "\"\"\"|'''").Count;
            if (triples % 2 == 1) tripleQuote = !tripleQuote;
            if (tripleQuote || triples > 0) continue;
            if (indent == 0)
            {
                label = Regex.IsMatch(row, @"^label\s+[\w.]+(?:\([^)]*\))?\s*:");
                skipIndent = -1;
                continue;
            }
            if (!label || raw.Length > 2048) continue;
            if (skipIndent >= 0 && indent > skipIndent) continue;
            skipIndent = -1;
            if (Regex.IsMatch(row, @"^(?:python|init|screen|transform|style|translate)\b.*:"))
            {
                skipIndent = indent;
                continue;
            }
            var match = RenLine.Match(raw);
            if (!match.Success || Regex.IsMatch(row, @"^(?:if|elif|while|for|assert|play|voice|stop|queue|image|scene|show|hide|define|default|return|call|jump|with|pause|window|sound|music|old|new)\b"))
                continue;
            string body = match.Groups[2].Value;
            Add(new[] { i }, body, match.Groups[1].Value, match.Groups[3].Value, false);
        }
    }

    public Encoding OutputEncoding(int mode)
    {
        if (mode == 1) return Original;
        if (mode == 2) return Original.CodePage == 65001 ? Original : new UTF8Encoding(false, true);
        if (mode == 3 || Original.CodePage == 932) return CodePage(936);
        return Original;
    }

    public static string Validate(string answer)
    {
        if (answer == null || answer.Length > 2400 || string.IsNullOrWhiteSpace(answer) ||
            answer.Any(c => char.IsControl(c) || c == (char)96) || Control.IsMatch(answer.Trim()))
            throw new InvalidDataException("译文为空、过长或含控制符号，请改用单句模式或手动校对。");
        try { new UTF8Encoding(false, true).GetByteCount(answer); }
        catch (EncoderFallbackException) { throw new InvalidDataException("译文包含不完整的字符，请手动校对。"); }
        return answer.Trim();
    }

    // Legacy SCE engines have a fixed line budget. Split without dropping any characters.
    static int Width(string s) { return s.Sum(c => c < 128 ? 1 : 2); }
    void Wrap(string[] output, Passage part, string value)
    {
        int left = Width(value);
        int begin = 0;
        for (int j = 0; j < part.Rows.Length; j++)
        {
            int index = part.Rows[j] * 2;
            string raw = parts[index];
            string prefix = raw.Substring(0, raw.Length - raw.TrimStart().Length);
            string suffix = raw.Substring(raw.TrimEnd().Length);
            int room = Math.Max(62, Width(raw)) - Width(prefix) - Width(suffix);
            int lines = part.Rows.Length - j;
            int target = Math.Min(room, (left + lines - 1) / lines);
            int end = begin;
            int used = 0;
            while (end < value.Length && used < target)
            {
                int size = char.IsSurrogatePair(value, end) ? 2 : 1;
                int width = value[end] < 128 ? 1 : 2 * size;
                if (used + width > room) break;
                used += width;
                end += size;
            }
            output[index] = prefix + value.Substring(begin, end - begin) + suffix;
            begin = end;
            left -= used;
        }
        if (begin != value.Length)
            throw new InvalidDataException("超出原有行数，请缩短译文。");
    }

    // GBK uses a different middle dot and lacks the half-width Japanese quote pair.
    static string ChinesePunctuation(string value)
    {
        return value.Replace('・', '·').Replace('｢', '「').Replace('｣', '」');
    }

    public byte[] Render(IDictionary<string, string> translations, int mode)
    {
        var output = (string[])parts.Clone();
        Encoding encoding = OutputEncoding(mode);
        foreach (Passage part in Passages)
        {
            try
            {
                string value;
                if (!translations.TryGetValue(part.Source, out value))
                    throw new InvalidDataException("缺少译文。");
                value = Validate(value);
                if (encoding.CodePage == 936) value = ChinesePunctuation(value);
                if (extension == ".rpy" && value.Contains("\""))
                    throw new InvalidDataException("请将英文双引号改成中文引号。");
                encoding.GetByteCount(value);
                if (part.Wrap) Wrap(output, part, value);
                else
                {
                    string line = part.Prefix + value + part.Suffix;
                    if (extension == ".sce" && Width(line) > Math.Max(62, Width(Line(part.Rows[0]))))
                        throw new InvalidDataException("选项过长，请缩短译文。");
                    output[part.Rows[0] * 2] = line;
                }
            }
            catch (EncoderFallbackException)
            {
                throw new InvalidDataException(part.Location + "  存在 " + encoding.WebName + " 无法保存的字符，请校对或换编码。");
            }
            catch (InvalidDataException e) { throw new InvalidDataException(part.Location + "  " + e.Message); }
        }
        if (encoding.CodePage == 936)
            foreach (int row in messageRows) output[row * 2] = ChinesePunctuation(output[row * 2]);
        try
        {
            return encoding.GetPreamble().Concat(encoding.GetBytes(string.Concat(output))).ToArray();
        }
        catch (EncoderFallbackException)
        {
            throw new InvalidDataException(Name + " 的原有内容无法转为 " + encoding.WebName + "，请选择兼容编码。");
        }
    }
}

internal sealed class TranslationPlan
{
    public GameSource Game;
    public readonly List<Script> Scripts = new List<Script>();
    public readonly List<Passage> Unique = new List<Passage>();
    public int Total;
    public int Skipped;

    public static TranslationPlan Scan(GameSource game, IProgress<string> progress, CancellationToken cancel)
    {
        if (game.Translated || Storage.Inside(game.Root, Storage.Translations) ||
            String.Equals(game.Root, Storage.Normalize(Storage.Translations), StringComparison.OrdinalIgnoreCase))
            throw new InvalidDataException("请从原始游戏目录扫描，避免重复翻译已生成的副本。");
        var result = new TranslationPlan { Game = game };
        var seen = new HashSet<string>(StringComparer.Ordinal);
        long bytes = 0;
        foreach (string path in Storage.Files(game.Root, cancel))
        {
            if (!Script.Supported(path)) continue;
            string name = Storage.Relative(game.Root, path);
            long size = new FileInfo(path).Length;
            if (size > 8 * 1024 * 1024 || Regex.IsMatch(name, @"(?:^|\\)(?:tl|renpy|saves|save)\\", RegexOptions.IgnoreCase))
            {
                result.Skipped++;
                continue;
            }
            if ((bytes += size) > 64 * 1024 * 1024)
                throw new InvalidDataException("候选剧本超过 64 MB，请选择更具体的游戏目录。");
            progress.Report("正在识别  " + name);
            var script = Script.Read(name, File.ReadAllBytes(path));
            if (script == null) { result.Skipped++; continue; }
            result.Scripts.Add(script);
            foreach (var part in script.Passages)
            {
                result.Total++;
                if (seen.Add(part.Source)) result.Unique.Add(part);
            }
            if (result.Total > 150000) throw new InvalidDataException("文本超过 15 万段，请分目录处理。");
        }
        return result;
    }
}
