using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using System.Threading;
using System.Web.Script.Serialization;

// All paths are resolved relative to the launcher. Moving a portable installation
// together with its Library and Translations keeps image IDs and profiles stable.
internal static class Storage
{
    public static readonly string Home = AppDomain.CurrentDomain.BaseDirectory;
    public static readonly string Library = Path.Combine(Home, "Library");
    public static readonly string Translations = Path.Combine(Home, "Translations");
    public static readonly string Work = Path.Combine(Home, "Work");

    public static string Sha256(string text)
    {
        using (var sha = SHA256.Create())
            return BitConverter.ToString(sha.ComputeHash(Encoding.UTF8.GetBytes(text))).Replace("-", "");
    }

    public static string HashStream(Stream stream, CancellationToken cancel)
    {
        using (var sha = SHA256.Create())
        {
            var buffer = new byte[256 * 1024];
            int count;
            while ((count = stream.Read(buffer, 0, buffer.Length)) != 0)
            {
                cancel.ThrowIfCancellationRequested();
                sha.TransformBlock(buffer, 0, count, null, 0);
            }
            sha.TransformFinalBlock(new byte[0], 0, 0);
            return BitConverter.ToString(sha.Hash).Replace("-", "");
        }
    }

    public static string Normalize(string path)
    {
        string full = Path.GetFullPath(path);
        return full.Length == Path.GetPathRoot(full).Length ? full : full.TrimEnd('\\', '/');
    }

    public static bool Inside(string root, string file)
    {
        string parent = Normalize(root).TrimEnd('\\') + "\\";
        return Normalize(file).StartsWith(parent, StringComparison.OrdinalIgnoreCase);
    }

    public static string Relative(string root, string file)
    {
        if (!Inside(root, file)) throw new InvalidDataException("路径超出了所选目录。");
        return Normalize(file).Substring(Normalize(root).TrimEnd('\\').Length + 1);
    }

    public static string Child(string root, string relative)
    {
        if (string.IsNullOrWhiteSpace(relative) || Path.IsPathRooted(relative))
            throw new InvalidDataException("请使用相对路径。");
        string full = Path.GetFullPath(Path.Combine(root, relative));
        if (!Inside(root, full)) throw new InvalidDataException("相对路径必须位于指定目录内。");
        return full;
    }

    public static bool IsLink(string path)
    {
        return (File.GetAttributes(path) & FileAttributes.ReparsePoint) != 0;
    }

    // Traverse game files without following directory junctions or links to other installations.
    public static IEnumerable<string> Files(string root, CancellationToken cancel, Action<string> onDirectory = null, int depth = 0)
    {
        if (depth > 48) throw new IOException("游戏子目录层级过深。");
        if (IsLink(root)) yield break;
        if (depth != 0 && onDirectory != null) onDirectory(root);
        foreach (string file in Directory.EnumerateFiles(root))
        {
            cancel.ThrowIfCancellationRequested();
            if (!IsLink(file)) yield return file;
        }
        foreach (string folder in Directory.EnumerateDirectories(root))
        {
            cancel.ThrowIfCancellationRequested();
            string name = Path.GetFileName(folder);
            if (name.Equals(".git", StringComparison.OrdinalIgnoreCase) ||
                name.Equals(".svn", StringComparison.OrdinalIgnoreCase)) continue;
            foreach (string file in Files(folder, cancel, onDirectory, depth + 1)) yield return file;
        }
    }

    public static void WriteText(string path, string text)
    {
        string directory = Path.GetDirectoryName(Path.GetFullPath(path));
        Directory.CreateDirectory(directory);
        string temp = Path.Combine(directory, "." + Guid.NewGuid().ToString("N") + ".tmp");
        try
        {
            File.WriteAllText(temp, text, new UTF8Encoding(false));
            if (File.Exists(path)) File.Replace(temp, path, null);
            else File.Move(temp, path);
        }
        finally
        {
            if (File.Exists(temp)) File.Delete(temp);
        }
    }

    public static void WriteJson(string path, object value)
    {
        WriteText(path, new JavaScriptSerializer().Serialize(value));
    }

    public static T ReadJson<T>(string path) where T : class
    {
        if (!File.Exists(path)) return null;
        if (new FileInfo(path).Length > 65536) throw new InvalidDataException("配置文件过大。");
        return new JavaScriptSerializer().Deserialize<T>(File.ReadAllText(path));
    }

    public static void Stage(string target, Action<string> write)
    {
        string staging = Path.Combine(Path.GetDirectoryName(target), ".import-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(staging);
        try
        {
            write(staging);
            Directory.Move(staging, target);
        }
        finally
        {
            // Staging is a fresh directory created by this call, never the user's source or a previous copy.
            if (Directory.Exists(staging)) Directory.Delete(staging, true);
        }
    }

    public static void OpenFolder(string folder)
    {
        if (!Directory.Exists(folder)) Directory.CreateDirectory(folder);
        Process.Start(new ProcessStartInfo("explorer.exe", "\"" + folder + "\"") { UseShellExecute = false });
    }
}

internal sealed class GameSource
{
    public string Root;
    public string Id;
    public string Preferred;
    public bool Native;
    public bool Translated;
    public string[] ExclusiveEntries;
    public string SaveFolder;

    public string WorkFolder { get { return Path.Combine(Storage.Work, Id); } }

    public static GameSource Folder(string path)
    {
        string root = Storage.Normalize(path);
        if (!Directory.Exists(root) || Storage.IsLink(root))
            throw new InvalidDataException("请选择真实的游戏目录。");
        if (string.Equals(root, Path.GetPathRoot(root), StringComparison.OrdinalIgnoreCase) ||
            string.Equals(root, Storage.Normalize(Storage.Home), StringComparison.OrdinalIgnoreCase) ||
            Storage.Inside(root, Storage.Home))
            throw new InvalidDataException("请选择单个游戏目录，避免把整个磁盘或启动器目录作为游戏。");
        string id = "folder-" + Storage.Sha256(root.ToUpperInvariant()).Substring(0, 20);
        if (string.Equals(Path.GetDirectoryName(root), Storage.Library, StringComparison.OrdinalIgnoreCase) &&
            System.Text.RegularExpressions.Regex.IsMatch(Path.GetFileName(root), @"^[A-F0-9]{16}-[0-9]+$"))
            id = Path.GetFileName(root);
        bool translated = Storage.Inside(Storage.Translations, root);
        return new GameSource { Root = root, Id = id, Native = translated, Translated = translated };
    }

    public static GameSource Resolve(string[] input, IProgress<string> progress, CancellationToken cancel, bool forTranslation = false)
    {
        if (input.Length == 0) throw new InvalidDataException("请先选择游戏。");
        if (input.Length == 1 && Directory.Exists(input[0]))
        {
            string[] files = Directory.GetFiles(input[0]);
            var extensions = new HashSet<string>(files.Select(Path.GetExtension), StringComparer.OrdinalIgnoreCase);
            bool disc = extensions.Contains(".cue") || extensions.Contains(".iso") ||
                (extensions.Contains(".bin") && !extensions.Contains(".exe") && !files.Any(Script.Supported));
            if (!disc) return Folder(input[0]);
        }
        if (input.Length == 1 && string.Equals(Path.GetExtension(input[0]), ".exe", StringComparison.OrdinalIgnoreCase))
        {
            GameSource selected = Folder(Path.GetDirectoryName(Path.GetFullPath(input[0])));
            selected.Preferred = Path.GetFileName(input[0]);
            return selected;
        }

        Track track = Track.Open(input);
        progress.Report("正在识别光盘…");
        using (var file = new FileStream(track.FileName, FileMode.Open, FileAccess.Read, FileShare.Read, 128 * 1024))
        {
            string hash = Storage.HashStream(file, cancel);
            string id = hash.Substring(0, 16) + "-" + track.FirstSector;
            // Optional per-installation mappings keep existing, customized copies usable.
            string config = Path.Combine(Storage.Home, "Profiles", id + ".json");
            GameProfile profile = forTranslation ? null : Storage.ReadJson<GameProfile>(config);
            if (profile != null && string.Equals(profile.Sha256, hash, StringComparison.OrdinalIgnoreCase))
            {
                string mapped = Storage.Child(Storage.Home, profile.Folder);
                if (Directory.Exists(mapped))
                {
                    GameSource customized = Folder(mapped);
                    customized.Id = id;
                    customized.Preferred = profile.Entry;
                    customized.Native = profile.Native;
                    customized.ExclusiveEntries = profile.ExclusiveEntries;
                    if (!string.IsNullOrWhiteSpace(profile.SaveFolder))
                        customized.SaveFolder = Storage.Child(Storage.Home, profile.SaveFolder);
                    return customized;
                }
            }

            Directory.CreateDirectory(Storage.Library);
            string target = Path.Combine(Storage.Library, id);
            using (var mutex = new Mutex(false, "Local\\DiscImport-" + id))
            {
                try
                {
                    while (!mutex.WaitOne(200)) cancel.ThrowIfCancellationRequested();
                }
                catch (AbandonedMutexException) { }
                try
                {
                    cancel.ThrowIfCancellationRequested();
                    if (!Directory.Exists(target))
                    {
                        progress.Report("正在提取光盘数据，首次启动需要一些时间…");
                        Storage.Stage(target, staging => {
                            new DiscReader(file, track, cancel).Extract(staging);
                            Directory.CreateDirectory(Path.Combine(staging, "Save"));
                            cancel.ThrowIfCancellationRequested();
                        });
                    }
                    GameSource result = Folder(target);
                    result.Id = id;
                    return result;
                }
                finally { mutex.ReleaseMutex(); }
            }
        }
    }

    public GameSource LatestTranslation()
    {
        string pointer = Path.Combine(WorkFolder, "active.txt");
        if (Translated || !File.Exists(pointer) || new FileInfo(pointer).Length > 512) return null;
        string name = File.ReadAllText(pointer).Trim();
        if (!System.Text.RegularExpressions.Regex.IsMatch(name, @"^[0-9]{8}-[0-9]{6}-[a-f0-9]{8}$")) return null;
        string root = Path.Combine(Storage.Translations, Id, name);
        if (!Directory.Exists(root) || Storage.IsLink(root)) return null;
        return new GameSource { Root = root, Id = Id, Preferred = Preferred, Native = true, Translated = true };
    }
}

internal sealed class GameProfile
{
    public string Sha256 { get; set; }
    public string Folder { get; set; }
    public string Entry { get; set; }
    public bool Native { get; set; }
    public string[] ExclusiveEntries { get; set; }
    public string SaveFolder { get; set; }
}
