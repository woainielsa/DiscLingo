using System;
using System.Diagnostics;
using System.Drawing;
using System.IO;
using System.Windows.Forms;

internal sealed partial class Launcher
{
    TextBox endpoint, apiKey, localePath;
    ComboBox model, encoding;
    CheckBox single, native, local;

    Options GetOptions()
    {
        return new Options {
            Endpoint = endpoint.Text.Trim(), Model = model.Text.Trim(), LocalePath = localePath.Text.Trim(),
            Single = single.Checked, Native = native.Checked, UseTranslated = preferTranslation.Checked,
            EncodingMode = encoding.SelectedIndex, Local = local.Checked
        };
    }

    static ComboBox Combo(Control parent, int x, int y, int width, bool editable)
    {
        var field = new ComboBox {
            Font = Style.Font(10.5f), DropDownStyle = editable ? ComboBoxStyle.DropDown : ComboBoxStyle.DropDownList,
            ForeColor = Style.Ink, MaxDropDownItems = 8
        };
        field.SetBounds(x, y, width, 32);
        parent.Controls.Add(field);
        return field;
    }

    void BuildSettings()
    {
        var page = pages[SettingsTab];
        Style.Label(page, "模型服务", 0, 0, 170, 37, 15, true);
        var description = Style.Label(page, "兼容 OpenAI Chat Completions 接口", 156, 3, 453, 32, 9.5f);
        local = Style.Check(page, "使用本机 GGUF 模型", 624, 3, 224, saved.Local);
        var card = new Panel { BackColor = Color.White, Left = 0, Top = 49, Width = 848, Height = 221 };
        page.Controls.Add(card);
        Style.Label(card, "接口地址", 16, 15, 112, 33, 10, true);
        endpoint = Style.Field(card, saved.Endpoint, 132, 17, 692);
        Style.Label(card, "模型名称", 16, 63, 112, 33, 10, true);
        model = Combo(card, 132, 65, 552, true);
        model.Text = saved.Model;
        var getModels = Style.Button(card, "读取模型", 696, 60, 128, 38);
        getModels.Click += async (s, e) => {
            bool show = false;
            await RunJob(async (progress, cancel) => {
                var options = GetOptions();
                status.Text = "正在从 " + AiClient.BaseUri(options.Endpoint).Host + " 读取模型列表…";
                using (var client = new AiClient(options, apiKey.Text.Trim()))
                {
                    string[] names = await client.Models(cancel);
                    if (names.Length == 0) throw new InvalidDataException("列表为空，可手动填写服务提供的模型名称。");
                    model.Items.Clear();
                    model.Items.AddRange(names);
                    if (model.Text.Length == 0 || names.Length == 1) model.SelectedIndex = 0;
                    show = names.Length > 1;
                    status.Text = "读取到 " + names.Length + " 个模型。请选择支持对话或翻译的模型。";
                }
            });
            if (show) { model.Focus(); model.DroppedDown = true; }
        };
        Style.Label(card, "API 密钥", 16, 111, 112, 33, 10, true);
        apiKey = Style.Field(card, "", 132, 113, 330);
        apiKey.UseSystemPasswordChar = true;
        Style.Label(card, "选填，仅本次有效。修改地址会清空密钥。", 472, 111, 364, 33, 9);
        endpoint.TextChanged += (s, e) => {
            apiKey.Clear();
            model.Items.Clear();
        };
        Style.Label(card, "输出编码", 16, 162, 112, 33, 10, true);
        encoding = Combo(card, 132, 164, 330, false);
        encoding.Items.AddRange(new object[] { "自动（日文 CP932 转 GBK）", "保留原编码", "UTF-8", "简体中文 GBK" });
        encoding.SelectedIndex = Math.Max(0, Math.Min(3, saved.EncodingMode));
        single = Style.Check(card, "单句翻译（适合专用翻译模型）", 480, 161, 348, saved.Single);
        Action update = () => {
            endpoint.Enabled = apiKey.Enabled = model.Enabled = getModels.Enabled = !local.Checked;
            if (local.Checked)
            {
                apiKey.Clear();
                description.Text = "本机按需加载  ·  " + LocalModel.RequireModel().Name;
            }
            else description.Text = "兼容 OpenAI Chat Completions 接口";
        };
        local.CheckedChanged += (s, e) => {
            try
            {
                update();
                if (local.Checked) single.Checked = true;
            }
            catch (Exception error)
            {
                local.Checked = false;
                Inform(error.Message);
            }
        };
        if (saved.Local && LocalModel.Find() == null) local.Checked = false;
        update();
        Style.Label(page, "启动环境", 0, 285, 175, 39, 14, true);
        native = Style.Check(page, "始终使用 Windows 原生环境", 178, 290, 452, saved.Native);
        Style.Label(page, "转区工具", 0, 329, 127, 35, 10, true);
        localePath = Style.Field(page, saved.LocalePath, 132, 332, 552);
        var browse = Style.Button(page, "选择 LEProc", 696, 327, 152, 38);
        browse.Click += (s, e) => {
            using (var picker = new OpenFileDialog { Filter = "Locale Emulator|LEProc.exe", RestoreDirectory = true })
                if (picker.ShowDialog(this) == DialogResult.OK) localePath.Text = picker.FileName;
        };
        var help = Style.Button(page, "使用说明", 0, 395, 120, 42);
        help.Click += (s, e) => {
            try
            {
                Process.Start(new ProcessStartInfo("https://github.com/woainielsa/DiscLingo#readme") { UseShellExecute = true });
            }
            catch (Exception error) { Inform(error.Message); }
        };
        Style.Label(page, "转区工具可选，仅适用于 32 位原版游戏。", 135, 395, 535, 42, 9.5f);
        var save = Style.Button(page, "保存设置", 696, 395, 152, 42, true);
        save.Click += (s, e) => {
            try
            {
                Options selected = GetOptions();
                selected.Save();
                saved = selected;
                status.Text = "设置已保存到启动器旁的 DiscLingo.local.json。密钥仅在当前窗口使用。";
            }
            catch (Exception error) { Inform(error.Message); }
        };
    }
}
