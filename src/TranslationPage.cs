using System;
using System.Collections.Generic;
using System.Drawing;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using System.Windows.Forms;

internal sealed partial class Launcher
{
    TranslationPlan plan;
    TranslationCache cache;
    List<Passage> rows = new List<Passage>();
    DataGridView grid;
    Label summary, modelInfo, empty;
    TextBox search;
    Button preview, generate, openCopy, playCopy;

    void BuildTranslation()
    {
        var page = pages[TranslateTab];
        Style.Label(page, "识别与汉化", 0, 0, 175, 44, 16, true);
        Style.Label(page, "拖入光盘或游戏目录即可扫描", 180, 4, 350, 38);
        var disc = Style.Button(page, "选择光盘", 563, 0, 134, 42);
        disc.Click += (s, e) => BrowseDisc();
        var folder = Style.Button(page, "选择目录", 708, 0, 140, 42, true);
        folder.Click += (s, e) => BrowseFolder();
        summary = Style.Label(page, "", 0, 54, 523, 38, 9.5f);
        Style.Label(page, "搜索", 530, 55, 55, 36, 9.5f);
        search = Style.Field(page, "", 586, 60, 262);
        search.TextChanged += (s, e) => RefreshRows();
        grid = new DataGridView {
            VirtualMode = true, ReadOnly = true, RowHeadersVisible = false, MultiSelect = false,
            SelectionMode = DataGridViewSelectionMode.FullRowSelect, BackgroundColor = Color.White,
            GridColor = Style.Border, BorderStyle = BorderStyle.None, EnableHeadersVisualStyles = false,
            AllowUserToAddRows = false, AllowUserToDeleteRows = false, AllowUserToResizeRows = false,
            ColumnHeadersHeightSizeMode = DataGridViewColumnHeadersHeightSizeMode.DisableResizing,
            ColumnHeadersHeight = 35, AutoSizeColumnsMode = DataGridViewAutoSizeColumnsMode.Fill
        };
        grid.SetBounds(0, 101, 848, 232);
        grid.ColumnHeadersDefaultCellStyle = new DataGridViewCellStyle {
            BackColor = Style.Tint, ForeColor = Style.Ink, Font = Style.Font(9.5f, true)
        };
        grid.DefaultCellStyle = new DataGridViewCellStyle {
            BackColor = Color.White, ForeColor = Style.Ink, Font = Style.Font(9.5f),
            SelectionBackColor = Color.FromArgb(209, 232, 255), SelectionForeColor = Style.Ink,
            Padding = new Padding(5, 0, 5, 0)
        };
        grid.RowTemplate.Height = 33;
        foreach (string name in new[] { "文件 · 首次出现行号", "原文", "简体中文  ·  双击校对" })
        {
            grid.Columns.Add(new DataGridViewTextBoxColumn { HeaderText = name,
                SortMode = DataGridViewColumnSortMode.NotSortable, FillWeight = grid.Columns.Count == 0 ? 24 : 38 });
        }
        grid.CellValueNeeded += (s, e) => {
            if (e.RowIndex < 0 || e.RowIndex >= rows.Count) return;
            Passage row = rows[e.RowIndex];
            if (e.ColumnIndex == 0) e.Value = row.Location;
            if (e.ColumnIndex == 1) e.Value = row.Source;
            string value;
            if (e.ColumnIndex == 2 && cache != null && cache.Values.TryGetValue(row.Source, out value)) e.Value = value;
        };
        grid.CellDoubleClick += (s, e) => Edit(e.RowIndex);
        grid.KeyDown += (s, e) => {
            if (e.KeyCode == Keys.Enter && grid.CurrentCell != null)
            {
                e.SuppressKeyPress = true;
                Edit(grid.CurrentCell.RowIndex);
            }
        };
        page.Controls.Add(grid);
        empty = Style.Label(page, "", 0, 101, 848, 232, 11);
        empty.TextAlign = ContentAlignment.MiddleCenter;
        empty.BackColor = Color.White;
        empty.BringToFront();
        modelInfo = Style.Label(page, "", 0, 342, 688, 38, 9.5f);
        var config = Style.Button(page, "配置模型", 708, 342, 140, 37);
        config.Click += (s, e) => SelectTab(SettingsTab);
        preview = Style.Button(page, "试译 3 段", 0, 397, 132, 44);
        preview.Click += (s, e) => Translate(true);
        generate = Style.Button(page, "汉化并生成副本", 142, 397, 185, 44, true);
        generate.Click += (s, e) => Translate(false);
        openCopy = Style.Button(page, "查看副本", 563, 397, 134, 44);
        openCopy.Click += (s, e) => {
            var copy = plan.Game.LatestTranslation();
            if (copy != null) ShowDirectory(copy.Root);
            else RefreshRows();
        };
        playCopy = Style.Button(page, "运行副本", 708, 397, 140, 44);
        playCopy.Click += async (s, e) => {
            await RunJob(async (progress, cancel) => {
                var copy = plan.Game.LatestTranslation();
                if (copy == null) throw new InvalidDataException("副本已移动，请重新生成。");
                if (await Player.Run(this, copy, GetOptions(), progress, cancel)) status.Text = "已运行汉化副本。";
            });
        };
    }

    void ResetPlan()
    {
        plan = null;
        cache = null;
        search.Clear();
        RefreshRows();
    }

    void RefreshCache()
    {
        var options = GetOptions();
        cache = null;
        try
        {
            string name = options.Local ? LocalModel.RequireModel().Name : options.Model;
            modelInfo.Text = string.IsNullOrEmpty(name) ? "尚未选择模型，可先扫描剧本或双击手动翻译。" :
                name + (options.Single ? "  ·  单句" : "  ·  批量") + "  ·  " + encoding.Text;
            if (plan != null && plan.Unique.Count > 0) cache = new TranslationCache(plan, options);
        }
        finally { RefreshRows(); }
    }

    void RefreshRows()
    {
        string term = search.Text.Trim();
        rows = plan == null ? new List<Passage>() : plan.Unique;
        if (term.Length > 0)
            rows = rows.Where(p => {
                string value;
                return p.Source.IndexOf(term, StringComparison.OrdinalIgnoreCase) >= 0 ||
                    p.Location.IndexOf(term, StringComparison.OrdinalIgnoreCase) >= 0 ||
                    (cache != null && cache.Values.TryGetValue(p.Source, out value) && value.IndexOf(term, StringComparison.OrdinalIgnoreCase) >= 0);
            }).ToList();
        grid.RowCount = rows.Count;
        grid.Invalidate();
        grid.Visible = rows.Count != 0;
        empty.Visible = rows.Count == 0;
        empty.Text = plan == null ? "扫描支持的明文剧本\r\n\r\nSCE 对话块     /     KiriKiri  .ks     /     Ren’Py  .rpy" :
            plan.Unique.Count == 0 ? "未识别到可翻译的剧本。\r\n\r\n请确认已选中游戏目录，且文本未封装在资源包内。" : "没有匹配的文本";
        search.Enabled = plan != null && plan.Unique.Count > 0;
        bool canTranslate = plan != null && plan.Unique.Count != 0 && cache != null;
        int done = cache == null ? 0 : cache.Values.Count;
        preview.Enabled = canTranslate && done < plan.Unique.Count;
        generate.Enabled = canTranslate;
        generate.BackColor = canTranslate ? Style.Accent : Style.Border;
        generate.Text = canTranslate && done == plan.Unique.Count ? "生成汉化副本" : "汉化并生成副本";
        openCopy.Enabled = playCopy.Enabled = plan != null && plan.Game.LatestTranslation() != null;
        summary.Text = plan == null ? "扫描和预览原文均在本机完成" :
            plan.Scripts.Count + " 个剧本  ·  " + plan.Total + " 段  ·  已译 " + done + " / " + plan.Unique.Count +
            "（去重）" + (plan.Skipped == 0 ? "" : "  ·  跳过 " + plan.Skipped + " 个文件");
    }

    void Edit(int index)
    {
        if (operation != null || index < 0 || index >= rows.Count || cache == null) return;
        Passage item = rows[index];
        string previous;
        cache.Values.TryGetValue(item.Source, out previous);
        using (var dialog = new Form { Text = "校对译文", Font = Font, ClientSize = new Size(620, 344), BackColor = Style.Canvas,
            FormBorderStyle = FormBorderStyle.FixedDialog, MaximizeBox = false, MinimizeBox = false, StartPosition = FormStartPosition.CenterParent })
        {
            Style.Label(dialog, item.Location, 18, 10, 582, 36, 10, true);
            var original = new TextBox { Multiline = true, ReadOnly = true, ScrollBars = ScrollBars.Vertical,
                BackColor = Color.White, Text = item.Source, Left = 20, Top = 54, Width = 580, Height = 84 };
            dialog.Controls.Add(original);
            Style.Label(dialog, "简体中文  ·  同文同步替换，清空后可重新翻译", 18, 146, 584, 34);
            var editor = new TextBox { Multiline = true, Text = previous, Left = 20, Top = 187, Width = 580,
                Height = 80, MaxLength = 2400, ScrollBars = ScrollBars.Vertical };
            dialog.Controls.Add(editor);
            var save = Style.Button(dialog, "保存", 482, 286, 118, 40, true);
            var back = Style.Button(dialog, "取消", 356, 286, 114, 40);
            back.DialogResult = DialogResult.Cancel;
            dialog.CancelButton = back;
            dialog.AcceptButton = save;
            dialog.ActiveControl = editor;
            save.Click += (s, e) => {
                try
                {
                    using (cache.Lock()) cache.Save(new[] { item.Source }, new[] { editor.Text.Trim() });
                    dialog.DialogResult = DialogResult.OK;
                }
                catch (Exception ex) { MessageBox.Show(dialog, ex.Message, "校对译文"); }
            };
            if (dialog.ShowDialog(this) == DialogResult.OK)
            {
                RefreshRows();
                status.Text = "校对结果已保存在本机。重新生成副本后生效。";
            }
        }
    }

    bool Confirm(List<Passage> pending, Options options, bool trial)
    {
        string title = trial ? "试译" : "翻译并生成独立副本";
        if (options.Local)
        {
            string prompt = "本机模型  " + LocalModel.RequireModel().Name + "\r\n\r\n将在本机翻译 " + pending.Count +
                " 段原文。任务结束时会关闭本次启动的模型服务。\r\n\r\n" +
                (trial ? "试译结果会保存在本机。" : "将处理全部待译段落，搜索条件只影响显示。副本需要额外磁盘空间。") +
                "\r\n\r\n是否继续？";
            return MessageBox.Show(this, prompt, title, MessageBoxButtons.YesNo, MessageBoxIcon.Question) == DialogResult.Yes;
        }
        string address = AiClient.BaseUri(options.Endpoint).AbsoluteUri;
        string message = "服务  " + address + "\r\n模型  " + options.Model +
            "\r\n\r\n本次将发送 " + pending.Count + " 段去重原文，约 " + pending.Sum(p => p.Source.Length) +
            " 个字符。仅发送正文和翻译指令。云端服务可能按用量收费，并按服务商政策处理文本。\r\n\r\n" +
            (trial ? "试译结果会保存在本地缓存。" : "将处理全部待译段落，搜索条件只影响显示。副本需要额外磁盘空间。") +
            "\r\n\r\n是否继续？";
        return MessageBox.Show(this, message, title, MessageBoxButtons.YesNo, MessageBoxIcon.Question,
            MessageBoxDefaultButton.Button2) == DialogResult.Yes;
    }

    async void Translate(bool trial)
    {
        if (operation != null || plan == null || cache == null) return;
        var options = GetOptions();
        try
        {
            using (cache.Lock())
            {
                var pending = Translator.Pending(plan, cache, trial);
                if (pending.Count > 0)
                {
                    if (!options.Local && string.IsNullOrWhiteSpace(options.Model)) { SelectTab(SettingsTab); model.Focus(); return; }
                    if (!Confirm(pending, options, trial)) return;
                }
                string key = apiKey.Text.Trim();
                await RunJob(async (progress, cancel) => {
                    if (pending.Count > 0) await Translator.Translate(pending, cache, options, key, progress, cancel);
                    if (trial) status.Text = "试译完成。可双击校对，也可继续汉化剩余文本。";
                    else
                    {
                        string folder = await Task.Run(() => Translator.Export(plan, cache, options.EncodingMode, progress, cancel));
                        status.Text = "已生成副本  ·  " + Path.GetFileName(folder) + "  ·  可查看或运行副本";
                    }
                });
            }
        }
        catch (Exception error) { Inform(error.Message); }
        finally { RefreshRows(); }
    }
}
