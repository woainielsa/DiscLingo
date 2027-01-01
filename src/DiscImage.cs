using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;

// A track describes how the 2048 user bytes are packed into each physical CD sector.
internal sealed class Track
{
    public string FileName;
    public int SectorSize;
    public int DataOffset;
    public long FirstSector;

    static readonly Regex FileLine = new Regex(@"^\s*FILE\s+(?:""([^""]+)""|(.+?))\s+\S+\s*$", RegexOptions.IgnoreCase);
    static readonly Regex TrackLine = new Regex(@"^\s*TRACK\s+\d+\s+(\S+)", RegexOptions.IgnoreCase);
    static readonly Regex IndexLine = new Regex(@"^\s*INDEX\s+0?1\s+(\d+):(\d+):(\d+)", RegexOptions.IgnoreCase);

    static bool Is(string path, string suffix)
    {
        return String.Equals(Path.GetExtension(path), suffix, StringComparison.OrdinalIgnoreCase);
    }

    public static Track Open(string[] inputs)
    {
        if (inputs.Length == 1 && Directory.Exists(inputs[0]))
        {
            string[] items = Directory.GetFiles(inputs[0]);
            inputs = items.Where(f => Is(f, ".cue")).ToArray();
            if (inputs.Length == 0)
                inputs = items.Where(f => Is(f, ".bin") || Is(f, ".iso")).ToArray();
        }
        string[] cues = inputs.Where(p => Is(p, ".cue")).ToArray();
        if (cues.Length > 1 || (cues.Length == 0 && inputs.Length != 1))
            throw new InvalidDataException("请一次拖入一张光盘的文件。");
        string file = Path.GetFullPath(cues.Length == 1 ? cues[0] : inputs[0]);
        if (inputs.Length > 1 && inputs.Any(p => !Is(p, ".bin") && !Is(p, ".cue") && !Is(p, ".img")))
            throw new InvalidDataException("请一次拖入一张光盘的文件。");
        if (Is(file, ".bin") && File.Exists(Path.ChangeExtension(file, ".cue")))
            file = Path.ChangeExtension(file, ".cue");
        if (Is(file, ".bin") || Is(file, ".iso"))
            return new Track { FileName = file };
        if (!Is(file, ".cue"))
            throw new InvalidDataException("请选择 CUE、BIN、ISO 或含一张光盘的文件夹。");
        if (new FileInfo(file).Length > 1024 * 1024)
            throw new InvalidDataException("CUE 文件太大，请核对镜像格式。");

        byte[] bytes = File.ReadAllBytes(file);
        string directory = Path.GetDirectoryName(file);
        foreach (var encoding in new[] { Encoding.UTF8, Encoding.GetEncoding(932), Encoding.GetEncoding(936), Encoding.Unicode })
        {
            string name = null;
            string mode = null;
            foreach (string line in encoding.GetString(bytes).TrimStart('\uFEFF').Split('\n'))
            {
                var entry = FileLine.Match(line);
                if (entry.Success)
                {
                    name = entry.Groups[1].Success ? entry.Groups[1].Value : entry.Groups[2].Value;
                    mode = null;
                    continue;
                }
                var track = TrackLine.Match(line);
                if (track.Success)
                    mode = track.Groups[1].Value.ToUpperInvariant();
                var index = IndexLine.Match(line);
                if (mode == null || mode == "AUDIO" || name == null || !index.Success) continue;
                string image = Path.Combine(directory, Path.GetFileName(name));
                if (!File.Exists(image)) break;
                if (inputs.Length > 1 && !inputs.Any(p => string.Equals(Path.GetFullPath(p), image, StringComparison.OrdinalIgnoreCase)))
                    throw new InvalidDataException("拖入的数据文件与 CUE 引用的文件不一致，请核对文件名。");
                int stride, offset;
                switch (mode)
                {
                    case "MODE1/2048": stride = 2048; offset = 0; break;
                    case "MODE1/2352": stride = 2352; offset = 16; break;
                    case "MODE2/2352": stride = 2352; offset = 24; break;
                    case "MODE2/2336": stride = 2336; offset = 8; break;
                    default: throw new InvalidDataException("暂不支持数据轨 " + mode);
                }
                int seconds = int.Parse(index.Groups[2].Value);
                int frames = int.Parse(index.Groups[3].Value);
                if (seconds >= 60 || frames >= 75) throw new InvalidDataException("CUE 时间索引无效。");
                long first = checked((long.Parse(index.Groups[1].Value) * 60 + seconds) * 75 + frames);
                return new Track { FileName = image, SectorSize = stride, DataOffset = offset, FirstSector = first };
            }
        }
        throw new InvalidDataException("找不到 CUE 中的数据轨。请把配套的 BIN 和 CUE 放在同一个文件夹，并保留原文件名。");
    }
}

internal sealed class DiscReader
{
    const int Sector = 2048;
    readonly Stream stream;
    readonly Track track;
    readonly byte[] buffer = new byte[Sector * 64];
    readonly CancellationToken cancel;
    readonly HashSet<uint> visited = new HashSet<uint>();
    Encoding names;
    long remaining;
    int fileCount;

    public DiscReader(Stream stream, Track track, CancellationToken cancel)
    {
        this.stream = stream;
        this.track = track;
        this.cancel = cancel;
    }

    void Read(long sector, byte[] data, int size)
    {
        cancel.ThrowIfCancellationRequested();
        int used = 0;
        while (used < size)
        {
            long start = checked((sector + track.FirstSector) * track.SectorSize + track.DataOffset);
            int count = track.SectorSize == Sector ? size - used : Math.Min(Sector, size - used);
            if (start < 0 || start > stream.Length - count)
                throw new InvalidDataException("镜像数据不完整。");
            stream.Position = start;
            int end = used + count;
            while (used < end)
            {
                int read = stream.Read(data, used, end - used);
                if (read == 0) throw new EndOfStreamException();
                used += read;
            }
            sector++;
        }
    }

    byte[] Root()
    {
        if (track.SectorSize == 0)
        {
            foreach (var format in new[] { new[] {2048,0}, new[] {2352,16}, new[] {2352,24}, new[] {2336,8} })
            {
                track.SectorSize = format[0];
                track.DataOffset = format[1];
                Read(16, buffer, Sector);
                if (Encoding.ASCII.GetString(buffer, 1, 5) == "CD001") break;
            }
        }
        byte[] root = null;
        names = Encoding.GetEncoding(932);
        for (int i = 16; i < 48; i++)
        {
            Read(i, buffer, Sector);
            if (Encoding.ASCII.GetString(buffer, 1, 5) != "CD001" || buffer[0] == 255) break;
            bool joliet = buffer[0] == 2 && buffer[88] == '%' && buffer[89] == '/' && "@CE".Contains((char)buffer[90]);
            if (buffer[0] != 1 && !joliet) continue;
            if (BitConverter.ToUInt16(buffer, 128) != Sector || buffer[156] < 34) continue;
            root = buffer.Skip(156).Take(34).ToArray();
            if (joliet)
            {
                names = Encoding.BigEndianUnicode;
                break;
            }
        }
        if (root == null || (root[25] & 2) == 0)
            throw new InvalidDataException("没有找到 ISO 9660 或 Joliet 数据分区。请检查光盘类型和 CUE。");
        return root;
    }

    public void Extract(string folder)
    {
        remaining = checked(stream.Length * 2);
        Walk(Root(), 0, folder, 0);
    }

    void Walk(byte[] record, int offset, string path, int depth)
    {
        cancel.ThrowIfCancellationRequested();
        uint block = BitConverter.ToUInt32(record, offset + 2);
        uint length = BitConverter.ToUInt32(record, offset + 10);
        byte flags = record[offset + 25];
        remaining -= length;
        if (++fileCount > 100000 || depth > 32 || remaining < 0 || (flags & 128) != 0 ||
            record[offset + 1] != 0 || record[offset + 26] != 0 || record[offset + 27] != 0)
            throw new InvalidDataException("光盘目录超出支持范围。");
        if ((flags & 2) == 0)
        {
            using (var output = new FileStream(path, FileMode.CreateNew, FileAccess.Write, FileShare.None))
            {
                long bytesLeft = length;
                while (bytesLeft > 0)
                {
                    int size = (int)Math.Min(bytesLeft, buffer.Length);
                    Read(block, buffer, size);
                    output.Write(buffer, 0, size);
                    bytesLeft -= size;
                    block += (uint)(size / Sector);
                }
            }
            return;
        }
        if (length > 16 * 1024 * 1024 || !visited.Add(block))
            throw new InvalidDataException("光盘目录无效。");
        Directory.CreateDirectory(path);
        var directory = new byte[length];
        Read(block, directory, directory.Length);
        for (int pos = 0; pos < directory.Length; )
        {
            int span = directory[pos];
            if (span == 0)
            {
                pos = (pos / Sector + 1) * Sector;
                continue;
            }
            if (span < 34 || pos + span > directory.Length || 33 + directory[pos + 32] > span)
                throw new InvalidDataException("目录记录损坏。");
            int size = directory[pos + 32];
            if (size != 1 || directory[pos + 33] > 1)
            {
                if (names == Encoding.BigEndianUnicode && size % 2 != 0)
                    throw new InvalidDataException("Joliet 文件名损坏。");
                string name = names.GetString(directory, pos + 33, size);
                name = Regex.Replace(name, @";\d+$", "").TrimEnd('.', ' ');
                if (name.Length == 0 || name.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0 || name.Contains("\uFFFD") ||
                    Regex.IsMatch(name, @"^(CON|PRN|AUX|NUL|COM\d|LPT\d)(\.|$)", RegexOptions.IgnoreCase))
                    throw new InvalidDataException("光盘包含无效的 Windows 文件名。");
                Walk(directory, pos, Path.Combine(path, name), depth + 1);
            }
            pos += span;
        }
    }
}
