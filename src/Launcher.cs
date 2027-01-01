using System;
using System.Drawing;
using System.IO;
using System.Linq;
using System.Net;
using System.Reflection;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Forms;

[assembly: AssemblyTitle("DiscLingo")]
[assembly: AssemblyDescription("Windows 光盘游戏启动器与 AI 汉化助手")]
[assembly: AssemblyProduct("DiscLingo")]
[assembly: AssemblyVersion("1.0.0.0")]
[assembly: AssemblyFileVersion("1.0.0.0")]

internal sealed partial class Launcher : Form
{
    const int PlayTab = 0, TranslateTab = 1, SettingsTab = 2;
    readonly Panel header = new Panel();
    readonly Panel[] pages = { new Panel(), new Panel(), new Panel() };
    readonly Button[] tabs = new Button[3];
    Options saved = Options.Load();
    Label status;
    Button stop;
    CheckBox preferTranslation;
    CancellationTokenSource operation;
    int current;

    public Launcher(string[] args)
    {
        SuspendLayout();
        AutoScaleMode = AutoScaleMode.Dpi;
        AutoScaleDimensions = new SizeF(96, 96);
        Font = Style.Font(10);
        Text = "DiscLingo  ·  光盘游戏启动器";
        Icon = Icon.ExtractAssociatedIcon(Application.ExecutablePath);
        StartPosition = FormStartPosition.CenterScreen;
        FormBorderStyle = FormBorderStyle.FixedSingle;
        MaximizeBox = false;
        BackColor = Style.Canvas;
        ClientSize = new Size(900, 610);
        AllowDrop = true;

        header.SetBounds(0, 0, 900, 74);
        header.BackColor = Color.White;
        Controls.Add(header);
        header.Controls.Add(new PictureBox { Image = Icon.ToBitmap(), Left = 28, Top = 18, Width = 38, Height = 38,
            SizeMode = PictureBoxSizeMode.Zoom });
        var brand = Style.Label(header, "DiscLingo", 74, 9, 148, 54, 18, true);
        brand.Font = new Font("Segoe UI", 18, FontStyle.Bold);
        Style.Label(header, "光盘游戏启动器", 222, 16, 170, 44, 10);
        string[] names = { "启动游戏", "AI 汉化", "设置" };
        for (int i = 0; i < pages.Length; i++)
        {
            int index = i;
            pages[i].SetBounds(26, 96, 848, 444);
            Controls.Add(pages[i]);
            tabs[i] = Style.Button(header, names[i], 513 + i * 123, 16, 115, 42);
            tabs[i].FlatAppearance.BorderSize = 0;
            tabs[i].Click += (s, e) => SelectTab(index);
        }
        var footer = new Panel { BackColor = Color.White, Left = 0, Top = 558, Width = 900, Height = 52 };
        Controls.Add(footer);
        status = Style.Label(footer, "", 25, 0, 728, 52, 9.5f);
        stop = Style.Button(footer, "取消", 768, 8, 104, 36);
        stop.Visible = false;
        stop.Click += (s, e) => Cancel();
        BuildPlay();
        BuildSettings();
        BuildTranslation();
        bool translate = args.Length > 0 && args[0].Equals("--translate", StringComparison.OrdinalIgnoreCase);
        if (translate) args = args.Skip(1).ToArray();
        SelectTab(translate ? TranslateTab : PlayTab);
        DragEnter += (s, e) => e.Effect = operation == null && e.Data.GetDataPresent(DataFormats.FileDrop)
            ? DragDropEffects.Copy : DragDropEffects.None;
        DragDrop += (s, e) => AcceptFiles((string[])e.Data.GetData(DataFormats.FileDrop));
        FormClosing += (s, e) => {
            if (operation != null && e.CloseReason == CloseReason.UserClosing)
            {
                e.Cancel = true;
                Cancel();
            }
        };
        if (args.Length > 0) Shown += (s, e) => AcceptFiles(args);
        ResumeLayout(true);
    }

    void BuildPlay()
    {
        var page = pages[PlayTab];
        var banner = new Panel { BackgroundImage = Style.Banner(), BackgroundImageLayout = ImageLayout.Stretch,
            Width = 848, Height = 296 };
        page.Controls.Add(banner);
        var disc = Style.Button(banner, "选择光盘文件", 41, 212, 160, 46, true);
        disc.BackColor = Color.FromArgb(120, 239, 216);
        disc.ForeColor = Style.Ink;
        disc.Click += (s, e) => BrowseDisc();
        var folder = Style.Button(banner, "选择游戏目录", 213, 212, 156, 46);
        folder.BackColor = Color.FromArgb(40, 66, 108);
        folder.FlatAppearance.BorderColor = Color.FromArgb(101, 133, 180);
        folder.ForeColor = Color.White;
        folder.Click += (s, e) => BrowseFolder();
        preferTranslation = Style.Check(page, "优先启动已生成的汉化副本", 3, 317, 375, saved.UseTranslated);
        preferTranslation.CheckedChanged += (s, e) => {
            try { saved.UseTranslated = preferTranslation.Checked; saved.Save(); }
            catch (Exception error) { Inform(error.Message); }
        };
        var library = Style.Button(page, "打开游戏库", 696, 314, 151, 40);
        library.Click += (s, e) => ShowDirectory(Storage.Library);
        Style.Label(page, "需要翻译游戏？", 0, 370, 185, 32, 11, true);
        Style.Label(page, "进入 AI 汉化页，先在本机扫描剧本，再选择模型试译。", 0, 402, 622, 31);
        var open = Style.Button(page, "进入 AI 汉化", 696, 386, 151, 42, true);
        open.Click += (s, e) => SelectTab(TranslateTab);
    }

    internal void SelectTab(int index)
    {
        if (operation != null) return;
        current = index;
        for (int i = 0; i < tabs.Length; i++)
        {
            pages[i].Visible = index == i;
            tabs[i].BackColor = index == i ? Style.Tint : Color.White;
            tabs[i].ForeColor = index == i ? Style.Accent : Style.Muted;
        }
        if (index == PlayTab) status.Text = "离线启动   ·   支持 Windows 32 位和 64 位游戏   ·   仅打开你信任的光盘和程序";
        if (index == TranslateTab)
        {
            status.Text = "扫描在本机完成。试译、汉化前会显示发送范围和目标服务。";
            try { RefreshCache(); }
            catch (Exception e) { status.Text = e.Message; }
        }
        if (index == SettingsTab) status.Text = "当前窗口立即采用修改。点击“保存设置”可供下次启动使用，密钥仅本次有效。";
    }

    void BrowseDisc()
    {
        using (var browse = new OpenFileDialog {
            Filter = "光盘文件或游戏主程序|*.cue;*.bin;*.iso;*.exe|光盘镜像|*.cue;*.bin;*.iso|游戏程序|*.exe",
            Multiselect = true, RestoreDirectory = true, Title = "选择一张光盘的文件或游戏主程序"
        })
            if (browse.ShowDialog(this) == DialogResult.OK) AcceptFiles(browse.FileNames);
    }

    void BrowseFolder()
    {
        using (var picker = new FolderBrowserDialog { Description = "请选择游戏目录或包含一张光盘的目录", ShowNewFolderButton = false })
            if (picker.ShowDialog(this) == DialogResult.OK) AcceptFiles(new[] { picker.SelectedPath });
    }

    void ShowDirectory(string folder)
    {
        try { Storage.OpenFolder(folder); }
        catch (Exception ex) { Inform(ex.Message); }
    }

    void Inform(string message)
    {
        MessageBox.Show(this, message, "DiscLingo", MessageBoxButtons.OK, MessageBoxIcon.Information);
    }

    void Cancel()
    {
        if (operation == null) return;
        status.Text = "正在取消，已完成的译文会保存在本机…";
        stop.Enabled = false;
        operation.Cancel();
    }

    async Task RunJob(Func<IProgress<string>, CancellationToken, Task> action)
    {
        if (operation != null) return;
        var job = new CancellationTokenSource();
        operation = job;
        stop.Visible = stop.Enabled = true;
        header.Enabled = pages[current].Enabled = false;
        var progress = new Progress<string>(msg => { if (operation == job && !job.IsCancellationRequested) status.Text = msg; });
        try { await action(progress, job.Token); }
        catch (OperationCanceledException) { status.Text = "已取消。可再次开始，已保存的译文会自动复用。"; }
        catch (Exception e)
        {
            status.Text = e.Message;
            Inform(e.Message);
        }
        finally
        {
            header.Enabled = pages[current].Enabled = true;
            stop.Visible = false;
            operation = null;
            job.Dispose();
        }
    }

    async void AcceptFiles(string[] paths)
    {
        if (paths == null || paths.Length == 0 || operation != null) return;
        if (current == SettingsTab) SelectTab(TranslateTab);
        bool scan = current == TranslateTab;
        bool played = false;
        await RunJob(async (progress, cancel) => {
            if (scan) ResetPlan();
            var game = await Task.Run(() => GameSource.Resolve(paths, progress, cancel, scan));
            if (scan)
            {
                plan = await Task.Run(() => TranslationPlan.Scan(game, progress, cancel));
                RefreshCache();
                status.Text = plan.Unique.Count == 0
                    ? "没有识别到可用对白。请检查脚本是否为支持的明文格式。"
                    : "扫描完成。双击任一行可手动校对，重复原文共用译文。";
            }
            else played = await Player.Run(this, game, GetOptions(), progress, cancel);
        });
        if (played) Close();
    }

    [STAThread]
    static void Main(string[] args)
    {
        ServicePointManager.SecurityProtocol = SecurityProtocolType.SystemDefault;
        Application.EnableVisualStyles();
        Application.SetCompatibleTextRenderingDefault(false);
        Application.Run(new Launcher(args));
    }
}
