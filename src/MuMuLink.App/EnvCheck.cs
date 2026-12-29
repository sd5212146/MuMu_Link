using System.Diagnostics;
using System.Drawing.Drawing2D;
using MuMuLink.Core.Adb;
using MuMuLink.Core.Config;
using MuMuLink.Core.Utils;

namespace MuMuLink.App;

internal enum EnvLevel { Ok, Warn, Bad }

/// <summary>一条体检结果。Fix 为 null 表示这个只能靠人动手（比如掌机上点“允许”），就显示图文指引。</summary>
internal sealed class EnvItem
{
    public required string Name { get; init; }
    public EnvLevel Level { get; set; }
    public string Detail { get; set; } = "";
    public string? Guide { get; set; }
    public Action? Fix { get; set; }
    public string FixLabel { get; set; } = Lang.T("修复", "Fix");
}

/// <summary>
/// 面向小白用户的“一键检查环境 / 一键修复”。判断标准是：任何一条失败，屏幕上都必须有下一步动作，
/// 而不是“没反应”。只把真能自动修的做成按钮，修不了的给图文，不假装能修。
/// </summary>
internal static class EnvChecker
{
    public static List<EnvItem> Run(AdbManager adb, AppConfig cfg)
    {
        var items = new List<EnvItem>();

        // ---- 1. 系统位数 ----
        items.Add(new EnvItem
        {
            Name = Lang.T("操作系统", "Operating system"),
            Level = Environment.Is64BitOperatingSystem ? EnvLevel.Ok : EnvLevel.Bad,
            Detail = Environment.Is64BitOperatingSystem
                ? Lang.F("64 位 Windows（{0}）", "64-bit Windows ({0})", Environment.OSVersion.Version)
                : Lang.T("这台电脑是 32 位系统，本程序需要 64 位 Windows 10/11",
                         "This PC runs 32-bit Windows; MuMuLink needs 64-bit Windows 10/11"),
            Guide = Environment.Is64BitOperatingSystem ? null
                : Lang.T("换一台 64 位的 Win10/11 电脑", "Use a 64-bit Windows 10/11 PC"),
        });

        // ---- 2. adb 用的是哪一份、版本够不够（L-07：系统里 2014 年的 1.0.32 会互杀 server）----
        string? adbPath = AppPaths.ResolveAdb();
        var adbItem = new EnvItem
        {
            Name = Lang.T("连接工具 adb", "ADB tool"),
            Level = EnvLevel.Bad,
            Detail = Lang.T("找不到 adb.exe", "adb.exe not found"),
        };
        if (adbPath != null)
        {
            string ver = "";
            try { ver = ReadAdbVersion(adbPath); } catch { /* 拿不到版本就按可用处理 */ }
            bool old = ver.Contains("1.0.32") || ver.Contains("1.0.31") || ver.Contains("1.0.2");
            adbItem.Level = old ? EnvLevel.Warn : EnvLevel.Ok;
            adbItem.Detail = old
                ? Lang.F("版本偏旧（{0}），可能和别的手机助手抢连接",
                         "Outdated version ({0}); may conflict with other phone tools", ver)
                : Lang.F("正常（{0}）", "OK ({0})", ver);
            if (old)
            {
                adbItem.FixLabel = Lang.T("改用内置版本", "Use bundled version");
                adbItem.Fix = () =>
                {
                    cfg.AdbPath = null;           // 清空自定义路径，让它重新优先用随包的 runtime\adb.exe
                    cfg.Save();
                    TryRestartAdbServer(adb);
                };
            }
        }
        else
        {
            adbItem.Guide = Lang.T(
                "发布包里应有一个 runtime 文件夹，里面要有 adb.exe。检查是不是只拷了 exe 没拷 runtime。",
                "The release package should include a runtime folder containing adb.exe. Make sure the whole folder was extracted.");
        }
        items.Add(adbItem);

        // ---- 3. adb 服务能不能起来 + 有没有多份 adb 抢端口 ----
        var serverItem = new EnvItem
        {
            Name = Lang.T("USB 通道服务", "ADB server"),
            Level = EnvLevel.Ok,
            Detail = Lang.T("正常", "OK"),
        };
        try
        {
            adb.EnsureServer();
            var probe = adb.Run("get-state", 6000);
            int n = Process.GetProcessesByName("adb").Length;
            if (n > 1)
            {
                serverItem.Level = EnvLevel.Warn;
                serverItem.Detail = Lang.F(
                    "电脑上有 {0} 个 adb 在跑（别的手机助手/投屏软件带来的），会互相抢设备",
                    "{0} adb processes are running (from other phone/mirroring tools); they fight over the device", n);
                serverItem.FixLabel = Lang.T("关掉多余的", "Close extras");
                serverItem.Fix = () =>
                {
                    try
                    {
                        adb.Run("kill-server", 8000);
                        foreach (var pr in Process.GetProcessesByName("adb"))
                        {
                            try { pr.Kill(true); pr.WaitForExit(2000); } catch { /* 权限不够就跳过 */ }
                        }
                    }
                    catch { }
                    TryRestartAdbServer(adb);
                };
            }
            else if (!probe.Ok && probe.StdOut.Length == 0 && probe.StdErr.Length == 0)
            {
                serverItem.Level = EnvLevel.Warn;
                serverItem.Detail = Lang.T("adb 服务响应慢，可能正被别的程序占着",
                                           "ADB server responds slowly; another program may be holding it");
            }
        }
        catch (Exception e)
        {
            serverItem.Level = EnvLevel.Bad;
            serverItem.Detail = Lang.T("起不来：", "Failed to start: ") + e.Message;
            serverItem.FixLabel = Lang.T("重启服务", "Restart service");
            serverItem.Fix = () => TryRestartAdbServer(adb);
        }
        items.Add(serverItem);

        // ---- 4. 设备状态（最常见的失败点，必须说人话）----
        var devItem = new EnvItem
        {
            Name = Lang.T("掌机连接", "Device connection"),
            Level = EnvLevel.Bad,
            Detail = Lang.T("没有检测到设备", "No device detected"),
        };
        try
        {
            var list = adb.ListDevices();
            var ready = list.Where(d => d.State == "device").ToList();
            var unauth = list.Where(d => d.State == "unauthorized").ToList();
            var offline = list.Where(d => d.State == "offline").ToList();

            if (ready.Count > 0)
            {
                devItem.Level = EnvLevel.Ok;
                devItem.Detail = ready.Count == 1
                    ? Lang.F("已连上 {0}", "Connected to {0}", ready[0].Model)
                    : Lang.F("已连上 {0} 台设备", "{0} devices connected", ready.Count);
            }
            else if (unauth.Count > 0)
            {
                devItem.Level = EnvLevel.Bad;
                devItem.Detail = Lang.T("电脑认到设备了，但掌机还没同意", "The PC sees the device, but it is not authorized yet");
                devItem.Guide = Lang.T(
                    "看掌机屏幕：应该有一个「允许 USB 调试吗？」的窗口。\n" +
                    "先勾上「一律允许使用这台计算机进行调试」，再点「允许」。\n" +
                    "没看到就把数据线拔了重插一次，盯着掌机屏幕。",
                    "Look at the device screen: an \"Allow USB debugging?\" dialog should appear.\n" +
                    "Tick \"Always allow from this computer\", then tap Allow.\n" +
                    "If you don't see it, unplug and replug the cable and watch the device screen.");
            }
            else if (offline.Count > 0)
            {
                devItem.Level = EnvLevel.Bad;
                devItem.Detail = Lang.T("设备显示离线（多半是线或接口不稳）", "Device shows offline (usually an unstable cable or port)");
                devItem.Guide = Lang.T(
                    "① 换一根数据线（很多线只能充电）；② 台式机改插机箱后面的 USB 口；\n" +
                    "③ 掌机上把「开发者选项 → USB 调试」关掉再打开。",
                    "1) Try another USB cable (many cables are charge-only); 2) On a desktop use a rear USB port;\n" +
                    "3) Toggle Developer options → USB debugging off and on.");
            }
            else
            {
                devItem.Level = EnvLevel.Bad;
                devItem.Detail = Lang.T("列表是空的：电脑完全没看到掌机", "The list is empty: the PC does not see the device at all");
                devItem.Guide = Lang.T(
                    "按这三步查，九成是前两步：\n" +
                    "① 掌机 设置 → 关于本机 → 连点「版本号」7 下 → 回到设置打开「开发者选项 → USB 调试」；\n" +
                    "② 插上线后在掌机通知栏把 USB 用途从「仅充电」改成「传输文件」；\n" +
                    "③ 换一根能传数据的线 / 换一个 USB 口。",
                    "Check these three steps (most failures are the first two):\n" +
                    "1) Device Settings → About device → tap \"Build number\" 7 times → Developer options → USB debugging;\n" +
                    "2) After plugging in, change USB mode in the notification shade from \"Charging only\" to \"File transfer\";\n" +
                    "3) Try a data-capable cable or a different USB port.");
            }
        }
        catch (Exception e)
        {
            devItem.Detail = Lang.T("读取设备列表失败：", "Failed to read device list: ") + e.Message;
        }
        items.Add(devItem);

        // ---- 5. 掌机是不是睡着没画面（L-06：休眠时编码器不出帧）----
        try
        {
            var ready = adb.ListDevices().FirstOrDefault(d => d.State == "device");
            var sleep = new EnvItem
            {
                Name = Lang.T("掌机屏幕", "Device screen"),
                Level = EnvLevel.Ok,
                Detail = Lang.T("亮着", "On"),
            };
            if (ready != null)
            {
                var r = adb.Shell(ready.Serial, "dumpsys power | grep mWakefulness=", 8000);
                if (r.StdOut.Contains("Asleep", StringComparison.OrdinalIgnoreCase))
                {
                    sleep.Level = EnvLevel.Warn;
                    sleep.Detail = Lang.T("掌机正在睡觉，画面会没有动静", "The device is asleep, so the picture will freeze");
                    sleep.Fix = () => adb.Shell(ready.Serial, "input keyevent 224", 5000);
                    sleep.FixLabel = Lang.T("唤醒它", "Wake it");
                }
                items.Add(sleep);
            }
        }
        catch { /* 拿不到就当没这条，不报假警 */ }

        // ---- 6. 设备端服务文件 ----
        string? jar = AppPaths.ResolveServerJar();
        items.Add(new EnvItem
        {
            Name = Lang.T("投屏服务文件", "Streaming service file"),
            Level = jar != null ? EnvLevel.Ok : EnvLevel.Bad,
            Detail = jar != null
                ? Lang.T("已找到", "Found")
                : Lang.T("缺少 scrcpy-server（掌机端要用的那个文件）", "scrcpy-server is missing (the file needed on the device)"),
            Guide = jar != null ? null
                : Lang.T("发布包的 runtime 文件夹里必须带这个文件；不要联网下载，重新解压一次包。",
                         "The runtime folder of the release package must contain this file; extract the package again."),
        });

        // ---- 7. 解码器 ----
        string? avDir = AppPaths.ResolveAvCodecDir();
        string? ff = AppPaths.ResolveFfmpeg();
        items.Add(new EnvItem
        {
            Name = Lang.T("画面解码器", "Video decoder"),
            Level = avDir != null || ff != null ? EnvLevel.Ok : EnvLevel.Bad,
            Detail = avDir != null
                ? Lang.T("已找到内置解码库（avcodec，进程内解码）", "Built-in decoder library found (avcodec, in-process)")
                : ff != null
                    ? Lang.T("已找到 ffmpeg（子进程解码，延迟偏高）", "ffmpeg found (subprocess decoding, higher latency)")
                    : Lang.T("找不到 avcodec-63.dll / ffmpeg.exe，画面解不出来（会连上但没画面）",
                             "avcodec-63.dll / ffmpeg.exe not found; video cannot be decoded (connects but no picture)"),
            Guide = avDir != null || ff != null ? null
                : Lang.T("发布包的 runtime 文件夹里必须带 avcodec-63.dll、avutil-61.dll（或 ffmpeg.exe）；重新解压一次包。",
                         "The runtime folder must contain avcodec-63.dll and avutil-61.dll (or ffmpeg.exe); extract the package again."),
        });

        // ---- 8. 配置里有没有留着坏开关（本轮真踩过：--decoder=mf 落盘导致 0 帧）----
        var cfgItem = new EnvItem
        {
            Name = Lang.T("程序设置", "App settings"),
            Level = EnvLevel.Ok,
            Detail = Lang.T("没有异常设置", "No suspicious settings"),
        };
        string backend = (cfg.DecoderBackend ?? "auto").Trim().ToLowerInvariant();
        if (backend == "mf")
        {
            cfgItem.Level = EnvLevel.Bad;
            cfgItem.Detail = Lang.T("解码方式被设成了「硬件解码」，这台机器上它会卡住不出画面",
                                    "Decoder is set to \"hardware decoding\", which freezes on this PC");
            cfgItem.Fix = () => { cfg.DecoderBackend = "auto"; cfg.Save(); };
            cfgItem.FixLabel = Lang.T("改回默认", "Reset to default");
        }
        items.Add(cfgItem);

        // ---- 9. 数据目录能不能写（日志、配置都往这里放）----
        var dirItem = new EnvItem
        {
            Name = Lang.T("存档位置", "Data folder"),
            Level = EnvLevel.Ok,
            Detail = AppPaths.DataDir,
        };
        try
        {
            Directory.CreateDirectory(AppPaths.DataDir);
            string probe = Path.Combine(AppPaths.DataDir, ".wtest");
            File.WriteAllText(probe, "x");
            File.Delete(probe);
        }
        catch (Exception e)
        {
            dirItem.Level = EnvLevel.Bad;
            dirItem.Detail = Lang.T("这个文件夹写不进去：", "Cannot write to this folder: ") + e.Message;
            dirItem.Fix = () => { try { Directory.CreateDirectory(AppPaths.DataDir); } catch { } };
            dirItem.FixLabel = Lang.T("重建它", "Recreate it");
        }
        items.Add(dirItem);

        return items;
    }

    private static string ReadAdbVersion(string adbPath)
    {
        var psi = new ProcessStartInfo
        {
            FileName = adbPath,
            Arguments = "version",
            UseShellExecute = false,
            CreateNoWindow = true,
            RedirectStandardOutput = true,
        };
        using var p = Process.Start(psi);
        if (p == null) return Lang.T("未知", "unknown");
        string outp = p.StandardOutput.ReadToEnd();
        p.WaitForExit(5000);
        var line = outp.Split('\n').FirstOrDefault(x => x.Contains("Android Debug Bridge")) ?? "";
        int idx = line.LastIndexOf(' ');
        return idx > 0 ? line[(idx + 1)..].Trim() : line.Trim();
    }

    private static void TryRestartAdbServer(AdbManager adb)
    {
        try { adb.Run("kill-server", 8000); } catch { }
        try { adb.EnsureServer(); } catch { }
    }
}

/// <summary>
/// 体检结果的一行：状态圆点 + 名称/说明，需要动手的项把图文步骤直接写在行内（不再另开弹窗），
/// 能自动修的给一个按钮。整行自绘，高度随文字自适应。
/// </summary>
internal sealed class EnvRow : Panel
{
    private const TextFormatFlags WrapFlags = TextFormatFlags.WordBreak | TextFormatFlags.NoPadding | TextFormatFlags.TextBoxControl;

    public EnvItem Item { get; }
    public event Action<EnvRow>? FixClicked;
    private readonly Button? _btn;
    private Rectangle _detailRect, _guideRect;

    public EnvRow(EnvItem it)
    {
        Item = it;
        BackColor = Theme.PanelBack;
        DoubleBuffered = true;
        if (it.Fix != null)
        {
            // 按钮宽度按文字实测算，避免英文长文案或高 DPI 下文字顶到边框
            var sz = TextRenderer.MeasureText(it.FixLabel, Theme.UiFont, new Size(int.MaxValue, int.MaxValue), TextFormatFlags.NoPadding);
            int bw = Math.Max(92, sz.Width + 30);
            _btn = Theme.MakeButton(it.FixLabel, bw);
            _btn.Cursor = Cursors.Hand;
            _btn.Click += (_, _) => FixClicked?.Invoke(this);
            Controls.Add(_btn);
        }
    }

    private string GuideText => Item.Guide == null ? "" : Lang.T("怎么做：", "How to fix: ") + Item.Guide;

    public void RecalcLayout()
    {
        const int padL = 28, padR = 8;
        int btnW = _btn != null ? _btn.Width + 12 : 0;
        int textW = Math.Max(180, Width - padL - padR - btnW);

        var nameSize = TextRenderer.MeasureText(Item.Name, Theme.UiBold, new Size(textW, 0), WrapFlags);
        int y = 6 + nameSize.Height + 2;
        var detailSize = TextRenderer.MeasureText(Item.Detail, Theme.UiFont, new Size(textW, 0), WrapFlags);
        _detailRect = new Rectangle(padL, y, textW, detailSize.Height + 2);
        y = _detailRect.Bottom + 2;

        if (!string.IsNullOrEmpty(Item.Guide))
        {
            int gw = Math.Max(80, textW - 12);
            var gs = TextRenderer.MeasureText(GuideText, Theme.UiFont, new Size(gw, 0), WrapFlags);
            _guideRect = new Rectangle(padL + 12, y + 2, gw, gs.Height + 2);
            y = _guideRect.Bottom + 4;
        }
        else _guideRect = Rectangle.Empty;

        int h = Math.Max(38, y + 4);
        if (_btn != null) _btn.Location = new Point(Width - padR - _btn.Width, 6);
        if (Height != h) Height = h;
        Invalidate();
    }

    protected override void OnPaint(PaintEventArgs e)
    {
        var g = e.Graphics;
        g.SmoothingMode = SmoothingMode.AntiAlias;
        g.Clear(Theme.PanelBack);

        Color lv = Item.Level switch { EnvLevel.Ok => Theme.Value, EnvLevel.Warn => Theme.Warn, _ => Theme.Bad };
        using (var b = new SolidBrush(lv)) g.FillEllipse(b, 8, 10, 9, 9);

        TextRenderer.DrawText(g, Item.Name, Theme.UiBold, new Point(28, 6), Theme.Text, TextFormatFlags.NoPadding);
        Color detailColor = Item.Level == EnvLevel.Ok ? Theme.TextDim : Theme.Text;
        TextRenderer.DrawText(g, Item.Detail, Theme.UiFont, _detailRect, detailColor, WrapFlags);

        if (!_guideRect.IsEmpty)
        {
            using var bar = new Pen(Color.FromArgb(140, Theme.Accent.R, Theme.Accent.G, Theme.Accent.B), 2f);
            g.DrawLine(bar, _guideRect.Left - 6, _guideRect.Top + 2, _guideRect.Left - 6, _guideRect.Bottom - 6);
            TextRenderer.DrawText(g, GuideText, Theme.UiFont, _guideRect, Theme.TextDim, WrapFlags);
        }

        using var line = new Pen(Color.FromArgb(60, Theme.Line.R, Theme.Line.G, Theme.Line.B));
        g.DrawLine(line, 0, Height - 1, Width, Height - 1);
    }
}

/// <summary>
/// 体检结果窗口：红/黄/绿三档 + 一句人话结论 + 能自动修的给按钮，修不了的把步骤直接写在行内。
/// 检查要跑 adb 命令（秒级），所以放在后台线程，不卡界面。
/// </summary>
internal sealed class EnvDialog : Form
{
    private readonly Func<List<EnvItem>> _run;
    private readonly Panel _body;
    private readonly Label _summary;
    private readonly Button _fixAll;
    private readonly Button _again;
    private readonly List<EnvRow> _rows = new();
    private List<EnvItem> _items = new();
    private bool _busy;

    public EnvDialog(Func<List<EnvItem>> run)
    {
        _run = run;
        Text = Lang.T("快捷检查", "Quick check");
        FormBorderStyle = FormBorderStyle.Sizable;
        StartPosition = FormStartPosition.CenterParent;
        MinimizeBox = false;
        MaximizeBox = true;
        BackColor = Theme.WindowBack;
        ForeColor = Theme.Text;
        Font = Theme.UiFont;
        AutoScaleMode = AutoScaleMode.None;
        ClientSize = new Size(700, 580);
        MinimumSize = new Size(560, 400);
        ShowInTaskbar = false;

        _summary = new Label
        {
            Dock = DockStyle.Top,
            Height = 46,
            Padding = new Padding(16, 14, 12, 0),
            ForeColor = Theme.TextDim,
            Text = Lang.T("正在检查…", "Checking…"),
            UseMnemonic = false,
        };

        _body = new Panel
        {
            Dock = DockStyle.Fill,
            AutoScroll = true,
            BackColor = Theme.PanelBack,
        };
        _body.Resize += (_, _) => RelayoutRows();
        Theme.EnableDarkScrollbars(_body);

        var bar = new Panel { Dock = DockStyle.Bottom, Height = 56, BackColor = Theme.BarBack };
        _fixAll = Theme.MakeButton(Lang.T("修复可自动修复的", "Fix what can be fixed"), 176, true);
        _fixAll.Location = new Point(16, 13);
        _again = Theme.MakeButton(Lang.T("重新检查", "Check again"), 104);
        _again.Location = new Point(_fixAll.Right + 8, 13);
        var close = Theme.MakeButton(Lang.T("关闭", "Close"), 84);
        close.Location = new Point(bar.Width - close.Width - 16, 13);
        bar.Controls.Add(_fixAll);
        bar.Controls.Add(_again);
        bar.Controls.Add(close);
        bar.Resize += (_, _) => close.Location = new Point(bar.ClientSize.Width - close.Width - 16, (bar.Height - close.Height) / 2);
        close.Anchor = AnchorStyles.Top | AnchorStyles.Right;

        // 规则：Fill 的控件必须第一个加，否则会被 Top/Bottom 挤掉（L-16）
        Controls.Add(_body);
        Controls.Add(bar);
        Controls.Add(_summary);

        _fixAll.Click += (_, _) => FixAll();
        _again.Click += (_, _) => LoadItems(() => { });
        close.Click += (_, _) => Close();

        Theme.DarkTitleBar(this);
        LoadItems(() => { });
    }

    private void LoadItems(Action done)
    {
        if (_busy) return;
        _busy = true;
        _fixAll.Enabled = false;
        _again.Enabled = false;
        _summary.ForeColor = Theme.TextDim;
        _summary.Text = Lang.T("正在检查…（要问一遍掌机，可能几秒）",
                               "Checking… (this queries the device and may take a few seconds)");
        Task.Run(() =>
        {
            List<EnvItem> items;
            try { items = _run(); }
            catch (Exception e)
            {
                items = new List<EnvItem>();
                items.Add(new EnvItem
                {
                    Name = Lang.T("检查本身出错", "The check itself failed"),
                    Level = EnvLevel.Bad,
                    Detail = e.Message,
                });
            }
            BeginInvoke(() => { Render(items); _busy = false; _again.Enabled = true; done(); });
        });
    }

    private void Render(List<EnvItem> items)
    {
        _items = items;
        _body.Controls.Clear();
        _rows.Clear();

        int ok = items.Count(i => i.Level == EnvLevel.Ok);
        int warn = items.Count(i => i.Level == EnvLevel.Warn);
        int bad = items.Count(i => i.Level == EnvLevel.Bad);
        _summary.ForeColor = bad > 0 ? Theme.Bad : warn > 0 ? Theme.Warn : Theme.Value;
        _summary.Text = bad > 0
            ? Lang.F("{0} 项需要处理，{1} 项建议调整，{2} 项正常", "{0} item(s) need attention, {1} to review, {2} OK", bad, warn, ok)
            : warn > 0
                ? Lang.F("基本正常，有 {0} 项建议调整", "Mostly OK, {0} item(s) to review", warn)
                : Lang.F("全部正常（{0} 项）", "All good ({0} items)", ok);
        _fixAll.Enabled = items.Any(i => i.Fix != null);

        foreach (var it in items)
        {
            var row = new EnvRow(it);
            row.FixClicked += r => RunFix(r.Item);
            _rows.Add(row);
            _body.Controls.Add(row);
        }
        RelayoutRows();
    }

    private void RelayoutRows()
    {
        int sb = SystemInformation.VerticalScrollBarWidth;
        int w = Math.Max(360, _body.ClientSize.Width - sb - 12);
        int y = 6;
        foreach (var r in _rows)
        {
            r.Width = w;
            r.RecalcLayout();
            r.Location = new Point(6, y);
            y += r.Height + 2;
        }
        _body.AutoScrollMinSize = new Size(0, y + 6);
    }

    private void RunFix(EnvItem it)
    {
        try { it.Fix?.Invoke(); }
        catch (Exception e)
        {
            Notice.Show(this, Lang.T("没修好：", "Fix failed: ") + e.Message, it.Name, MessageBoxButtons.OK, MessageBoxIcon.Warning);
        }
        LoadItems(() => { });
    }

    private void FixAll()
    {
        var list = _items.Where(i => i.Fix != null).ToList();
        if (list.Count == 0)
        {
            Notice.Show(this, Lang.T("没有能自动修复的项目。", "Nothing can be fixed automatically."),
                Lang.T("一键修复", "Auto-fix"), MessageBoxButtons.OK, MessageBoxIcon.Information);
            return;
        }
        var names = string.Join("\n", list.Select(i =>
            Lang.T("・", "- ") + i.Name + Lang.T("（", " (") + i.FixLabel + Lang.T("）", ")")));
        if (Notice.Show(this,
                Lang.F("准备自动处理下面 {0} 项：\n\n{1}\n\n继续？", "About to process {0} item(s):\n\n{1}\n\nContinue?", list.Count, names),
                Lang.T("一键修复", "Auto-fix"), MessageBoxButtons.YesNo, MessageBoxIcon.Question) != DialogResult.Yes) return;
        foreach (var it in list)
        {
            try { it.Fix!.Invoke(); }
            catch (Exception e) { Logger.W("修复失败 " + it.Name + ": " + e.Message); }
        }
        LoadItems(() => { });
    }
}
