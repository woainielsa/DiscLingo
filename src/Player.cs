using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Diagnostics;
using System.Drawing;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Forms;

internal sealed class Options
{
    static readonly string Config = Path.Combine(Storage.Home, "DiscLingo.local.json");
    public string Endpoint { get; set; }
    public string Model { get; set; }
    public string LocalePath { get; set; }
    public bool Native { get; set; }
    public bool Single { get; set; }
    public bool Local { get; set; }
    public bool UseTranslated { get; set; }
    public int EncodingMode { get; set; }

    public Options()
    {
        Endpoint = "http://127.0.0.1:1234/v1";
        Model = "";
        LocalePath = @"LocaleEmulator\LEProc.exe";
        UseTranslated = true;
    }

    public static Options Load()
    {
        try
        {
            Options saved = Storage.ReadJson<Options>(Config);
            if (saved != null) return saved;
            bool installed = LocalModel.Find() != null;
            return new Options { Local = installed, Single = installed };
        }
        catch (Exception) { return new Options(); }
    }
    public void Save()
    {
        // The API key never enters Options or the settings file.
        if (!string.IsNullOrWhiteSpace(Endpoint)) AiClient.BaseUri(Endpoint);
        if (Local) LocalModel.RequireModel();
        Storage.WriteJson(Config, this);
    }

    public string LocaleTool()
    {
        if (Native || string.IsNullOrWhiteSpace(LocalePath)) return null;
        string path = Path.IsPathRooted(LocalePath) ? LocalePath : Path.Combine(Storage.Home, LocalePath);
        if (!string.Equals(Path.GetFileName(path), "LEProc.exe", StringComparison.OrdinalIgnoreCase) || !File.Exists(path))
            return null;
        return path;
    }
}

internal static class Player
{
    static bool IsGameExe(string file, out bool x86)
    {
        x86 = false;
        using (var f = new BinaryReader(File.OpenRead(file)))
        {
            if (f.BaseStream.Length < 64 || f.ReadUInt16() != 0x5a4d) return false;
            f.BaseStream.Position = 60;
            int pe = f.ReadInt32();
            if (pe < 0 || pe > f.BaseStream.Length - 94) return false;
            f.BaseStream.Position = pe;
            if (f.ReadUInt32() != 0x4550) return false;
            int machine = f.ReadUInt16();
            x86 = machine == 0x14c;
            if (!x86 && machine != 0x8664) return false;
            f.BaseStream.Position = pe + 22;
            if ((f.ReadUInt16() & 0x2000) != 0) return false;
            f.BaseStream.Position = pe + 24 + 68;
            return f.ReadUInt16() == 2;
        }
    }

    static bool IsExtra(string file)
    {
        string name = Path.GetFileNameWithoutExtension(file);
        return Regex.IsMatch(name, @"^(unins|uninst|install|setup|dxsetup|directx|vcredist|vc_redist|dotnet|autorun|readme|config|unwise|regsvr|patch|update|卸载|設定|インストール)", RegexOptions.IgnoreCase);
    }

    internal static List<string> FindGames(string root, CancellationToken cancel)
    {
        var candidates = new List<string>();
        foreach (string file in Storage.Files(root, cancel))
        {
            if (!string.Equals(Path.GetExtension(file), ".exe", StringComparison.OrdinalIgnoreCase)) continue;
            bool x86;
            if (IsGameExe(file, out x86)) candidates.Add(file);
        }
        return candidates.OrderBy(IsExtra).ThenBy(f => f.Length).ToList();
    }

    internal static string Choose(IWin32Window owner, GameSource game, List<string> files)
    {
        string root = game.Root;
        if (!string.IsNullOrEmpty(game.Preferred))
        {
            string entry = Storage.Child(root, game.Preferred);
            string pref = files.FirstOrDefault(f => string.Equals(f, entry, StringComparison.OrdinalIgnoreCase));
            if (pref != null && !IsExtra(pref)) return pref;
        }
        string selection = Path.Combine(game.WorkFolder, "entry.txt");
        if (string.Equals(Path.GetDirectoryName(root), Storage.Library, StringComparison.OrdinalIgnoreCase))
            selection = root + ".txt";
        if (files.Count == 0)
            throw new InvalidDataException("未找到 Windows 32/64 位游戏程序。DOS、16 位 Windows 和主机游戏需要各自的运行环境。");
        if (File.Exists(selection) && new FileInfo(selection).Length < 8192)
        {
            string last = File.ReadAllText(selection).Trim();
            string match = files.FirstOrDefault(f => String.Equals(f.Substring(root.Length + 1), last, StringComparison.OrdinalIgnoreCase));
            if (match != null && !IsExtra(match)) return match;
        }
        var games = files.Where(f => !IsExtra(f)).ToList();
        if (games.Count == 1) return games[0];
        string autorun = Path.Combine(root, "autorun.inf");
        if (File.Exists(autorun) && !Storage.IsLink(autorun) && new FileInfo(autorun).Length < 65536)
        {
            var match = Regex.Match(File.ReadAllText(autorun), @"(?im)^\s*open\s*=\s*""?([^""\r\n]+?\.exe)""?\s*$");
            var entry = games.FirstOrDefault(f => String.Equals(f.Substring(root.Length + 1), match.Groups[1].Value, StringComparison.OrdinalIgnoreCase));
            if (match.Success && entry != null) return entry;
        }
        using (var prompt = new Form { Text = "选择游戏主程序", ClientSize = new Size(500, 306), StartPosition = FormStartPosition.CenterParent, Font = SystemFonts.MessageBoxFont, MinimizeBox = false, MaximizeBox = false })
        {
            var message = new Label { Text = games.Count == 0 ? "发现安装工具或配置程序，请确认要打开的文件。" : "找到多个程序，请选择游戏入口。下次将沿用这次的选择。", AutoSize = true, Left = 18, Top = 15 };
            var list = new ListBox { Left = 18, Top = 50, Width = 464, Height = 193, HorizontalScrollbar = true };
            foreach (var file in files) list.Items.Add(file.Substring(root.Length + 1));
            list.SelectedIndex = 0;
            var play = new Button { Text = "启动", Left = 372, Width = 110, Height = 36, Top = 252, DialogResult = DialogResult.OK };
            prompt.Controls.AddRange(new Control[] { message, list, play });
            prompt.AcceptButton = play;
            list.DoubleClick += (s,e) => { if (list.SelectedIndex >= 0) prompt.DialogResult = DialogResult.OK; };
            if (prompt.ShowDialog(owner) != DialogResult.OK || list.SelectedIndex < 0) return null;
            string result = files[list.SelectedIndex];
            if (!IsExtra(result)) Storage.WriteText(selection, (string)list.SelectedItem);
            return result;
        }
    }

    internal static ProcessStartInfo LaunchInfo(string exe, bool native, Options settings)
    {
        bool x86;
        if (!IsGameExe(exe, out x86)) throw new InvalidDataException("文件不是可用的 Windows 游戏程序。");
        string locale = x86 && !native && !IsExtra(exe) ? settings.LocaleTool() : null;
        return new ProcessStartInfo {
            FileName = locale ?? exe, Arguments = locale == null ? "" : "\"" + exe + "\"",
            WorkingDirectory = Path.GetDirectoryName(exe), UseShellExecute = false
        };
    }

    internal static bool AlreadyRunning(GameSource game)
    {
        if (game.ExclusiveEntries == null) return false;
        foreach (string entry in game.ExclusiveEntries)
        {
            string exe = Storage.Child(game.Root, entry);
            foreach (Process process in Process.GetProcessesByName(Path.GetFileNameWithoutExtension(exe)))
            {
                using (process)
                {
                    try
                    {
                        if (string.Equals(process.MainModule.FileName, exe, StringComparison.OrdinalIgnoreCase))
                            return true;
                    }
                    catch (Win32Exception) { }
                    catch (InvalidOperationException) { }
                }
            }
        }
        return false;
    }

    public static async Task<bool> Run(Form owner, GameSource source, Options settings, IProgress<string> status, CancellationToken cancel)
    {
        GameSource game = settings.UseTranslated ? source.LatestTranslation() ?? source : source;
        status.Report("正在查找游戏主程序…");
        List<string> files = await Task.Run(() => FindGames(game.Root, cancel));
        cancel.ThrowIfCancellationRequested();
        if (AlreadyRunning(game)) throw new InvalidOperationException("游戏已在运行，请先退出再切换版本。");
        if (game.SaveFolder != null) Directory.CreateDirectory(game.SaveFolder);
        string exe = Choose(owner, game, files);
        if (exe == null) return false;
        cancel.ThrowIfCancellationRequested();
        var start = LaunchInfo(exe, game.Native, settings);
        status.Report("正在启动 " + Path.GetFileName(exe));
        try
        {
            using (var child = Process.Start(start))
            {
                if (child == null) throw new InvalidOperationException("Windows 未能打开程序。");
            }
        }
        catch (Win32Exception error)
        {
            if (error.NativeErrorCode == 740)
                throw new InvalidOperationException("所选程序要求管理员权限。请在游戏目录中单独运行安装程序。");
            throw;
        }
        return true;
    }
}
