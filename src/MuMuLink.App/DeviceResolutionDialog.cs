using System.Text.RegularExpressions;
using MuMuLink.Core.Adb;
using MuMuLink.Core.Config;
using MuMuLink.Core.Utils;

namespace MuMuLink.App;

/// <summary>
/// 掌机输出分辨率弹窗：用 wm size / wm density 改掌机本身的显示分辨率（不是电脑窗口大小）。
/// 密度按比例同步缩放，界面元素看着不会忽大忽小；带「恢复原始」（wm size reset + 设回出厂密度覆盖值）。
/// </summary>
internal sealed class DeviceResolutionDialog : Form
{
    private readonly AdbManager _adb;
    private readonly AppConfig _cfg;
    private readonly string _serial;

    private int _physW, _physH, _physDensity;
    private int? _overW, _overH, _overDensity;
    private bool _hasState;

    private Label _curLabel = null!;
    private Label _infoLabel = null!;
    private Panel _choices = null!;
    private Label _status = null!;
    private Button _restore = null!;
    private Button _close = null!;
    private Button _apply = null!;
    private RadioButton[] _radios = Array.Empty<RadioButton>();
    private (int W, int H)[] _specs = Array.Empty<(int, int)>();
    private RadioButton _custom = null!;
    private TextBox _txtW = null!, _txtH = null!;
    private bool _busy;
    private bool _suppressCustom;

    public DeviceResolutionDialog(AdbManager adb, AppConfig cfg, string serial)
    {
        _adb = adb;
        _cfg = cfg;
        _serial = serial;

        Text = Lang.T("掌机输出分辨率", "Device output resolution");
        FormBorderStyle = FormBorderStyle.FixedDialog;
        StartPosition = FormStartPosition.CenterParent;
        MaximizeBox = false;
        MinimizeBox = false;
        ShowInTaskbar = false;
        BackColor = Theme.WindowBack;
        ForeColor = Theme.Text;
        Font = Theme.UiFont;
        AutoScaleMode = AutoScaleMode.None;

        // 说明文字按实际字体量出高度：高 DPI 下 9pt 字体一行就有 24px，写死高度会把后两行切掉
        // （上一版 58px 只容得下两行，用户看不到“调高/调低、改完会黑一下”的说明）
        string hintText = Lang.T(
            "这里改的是掌机自己的显示分辨率，不是电脑窗口：\n" +
            "调高更清晰、掌机更吃力；调低更流畅、字更糊。\n" +
            "改完掌机会黑一下，投屏会自动跟上。\n" +
            "想变回出厂分辨率，点左下角「恢复原始」。",
            "This changes the device's own screen resolution (not the PC window):\n" +
            "Higher = sharper on the PC, heavier on the device; lower = faster, softer text.\n" +
            "The device blinks briefly after applying; the stream follows automatically.\n" +
            "To undo, click \"Restore original\" at the bottom left.");
        var hintMeasured = TextRenderer.MeasureText(hintText, Font, new Size(464, 0), TextFormatFlags.WordBreak);
        int hintH = Math.Max(24, hintMeasured.Height) + 2;

        int y = 10;
        var hint = new Label
        {
            Text = hintText,
            AutoSize = false,
            Location = new Point(18, y),
            Size = new Size(464, hintH),
            ForeColor = Theme.TextDim,
            UseMnemonic = false,
        };
        y += hintH + 8;
        int curY = y;
        y += 26;
        int infoY = y;
        y += 28;
        int sepY = y;
        y += 8;
        int choicesY = y;
        y += 148;
        int sep2Y = y;
        y += 8;
        int statusY = y;

        _curLabel = new Label
        {
            Text = Lang.T("正在读取掌机当前分辨率…", "Reading current device resolution…"),
            AutoSize = false,
            Location = new Point(18, curY),
            Size = new Size(464, 24),
            ForeColor = Theme.Text,
            UseMnemonic = false,
        };
        _infoLabel = new Label
        {
            AutoSize = false,
            Location = new Point(18, infoY),
            Size = new Size(464, 24),
            ForeColor = Theme.TextDim,
            UseMnemonic = false,
        };
        var sep = new Panel
        {
            BackColor = Theme.Line,
            Location = new Point(18, sepY),
            Size = new Size(464, 1),
        };
        _choices = new Panel
        {
            Location = new Point(18, choicesY),
            Size = new Size(464, 140),
            BackColor = Theme.PanelBack,
        };
        var sep2 = new Panel
        {
            BackColor = Theme.Line,
            Location = new Point(18, sep2Y),
            Size = new Size(464, 1),
        };
        _status = new Label
        {
            AutoSize = false,
            Location = new Point(18, statusY),
            Size = new Size(464, 24),
            ForeColor = Theme.TextDim,
            UseMnemonic = false,
        };
        // 底部按钮条 54px + 状态文字下方留白
        ClientSize = new Size(500, statusY + 26 + 12 + 54);

        var bottom = new Panel { Dock = DockStyle.Bottom, Height = 54, BackColor = Theme.BarBack };
        _restore = Theme.MakeButton(Lang.T("恢复原始", "Restore original"), 116);
        _restore.Location = new Point(18, 12);
        _close = Theme.MakeButton(Lang.T("关闭", "Close"), 84);
        _apply = Theme.MakeButton(Lang.T("应用", "Apply"), 84, true);
        bottom.Controls.AddRange(new Control[] { _restore, _close, _apply });
        bottom.Resize += (_, _) =>
        {
            _apply.Location = new Point(bottom.ClientSize.Width - _apply.Width - 16, (bottom.Height - _apply.Height) / 2);
            _close.Location = new Point(_apply.Left - _close.Width - 8, (bottom.Height - _close.Height) / 2);
        };

        Controls.AddRange(new Control[] { hint, _curLabel, _infoLabel, sep, _choices, sep2, _status, bottom });
        _restore.Click += async (_, _) => await OnRestoreAsync();
        _apply.Click += async (_, _) => await OnApplyAsync();
        _close.Click += (_, _) => Close();

        SetBusy(true);
    }

    protected override async void OnShown(EventArgs e)
    {
        base.OnShown(e);
        Theme.DarkTitleBar(this);
        await ReloadAsync(first: true);
    }

    private void SetBusy(bool busy)
    {
        _busy = busy;
        _apply.Enabled = _close.Enabled = !busy;
        if (_hasState) _restore.Enabled = !busy;
        else _restore.Enabled = false;
    }

    private async Task ReloadAsync(bool first)
    {
        var (rs, rd) = await Task.Run(() =>
        {
            var a = _adb.Shell(_serial, "wm size", 8000);
            var b = _adb.Shell(_serial, "wm density", 8000);
            return (a, b);
        });

        string raw = (rs.StdOut + " " + rs.StdErr + " " + rd.StdOut + " " + rd.StdErr).Trim();
        var ms = Regex.Match(rs.StdOut, @"Physical size:\s*(\d+)x(\d+)");
        var md = Regex.Match(rd.StdOut, @"Physical density:\s*(\d+)");
        if (!rs.Ok || !rd.Ok || !ms.Success || !md.Success)
        {
            _curLabel.Text = Lang.T("读不到掌机当前分辨率。", "Cannot read the current device resolution.");
            _status.Text = raw.Length > 180 ? raw[..180] : raw;
            _hasState = false;
            SetBusy(false);
            return;
        }

        _physW = int.Parse(ms.Groups[1].Value);
        _physH = int.Parse(ms.Groups[2].Value);
        _physDensity = int.Parse(md.Groups[1].Value);

        var mo = Regex.Match(rs.StdOut, @"Override size:\s*(\d+)x(\d+)");
        _overW = mo.Success ? int.Parse(mo.Groups[1].Value) : null;
        _overH = mo.Success ? int.Parse(mo.Groups[2].Value) : null;
        var mdo = Regex.Match(rd.StdOut, @"Override density:\s*(\d+)");
        _overDensity = mdo.Success ? int.Parse(mdo.Groups[1].Value) : null;

        // 首次操作这台设备前，记下出厂密度覆盖值（例如本机被厂商设成 266，恢复时不能简单 reset）
        if (_cfg.ResBaseSerial != _serial)
        {
            _cfg.ResBaseSerial = _serial;
            _cfg.ResBaseDensityOverride = _overDensity ?? 0;
            _cfg.Save();
        }

        _hasState = true;
        int curW = _overW ?? _physW, curH = _overH ?? _physH;
        _curLabel.Text = _overW != null
            ? Lang.F("当前：{0}×{1}（原始 {2}×{3}）", "Current: {0}×{1} (native {2}×{3})", curW, curH, _physW, _physH)
            : Lang.F("当前：{0}×{1}（原始分辨率）", "Current: {0}×{1} (native)", curW, curH);
        _infoLabel.Text = Lang.F("掌机出厂分辨率：{0}×{1}", "Factory resolution: {0}×{1}", _physW, _physH);

        if (first)
        {
            BuildChoices(curW, curH);
            SetStatus(Lang.T("选好之后点右下角「应用」。", "Pick one, then click Apply."));
        }
        else
        {
            // 应用/恢复后，选中项跟着当前真实的掌机分辨率走
            SyncSelection(curW, curH);
        }
        SetBusy(false);
    }

    private void BuildChoices(int curW, int curH)
    {
        _choices.SuspendLayout();
        _choices.Controls.Clear();

        _specs = new[]
        {
            (_physW * 3 / 2, _physH * 3 / 2),
            (_physW * 2, _physH * 2),
            (_physW * 3 / 4, _physH * 3 / 4),
        };
        string[] texts =
        {
            Lang.F("1.5 倍（{0}×{1}）—— 更清晰一点，比较稳", "1.5× ({0}×{1}) — sharper, still comfortable", _specs[0].W, _specs[0].H),
            Lang.F("2 倍（{0}×{1}）—— 最清晰，游戏性能要求高", "2× ({0}×{1}) — sharpest, needs GPU headroom", _specs[1].W, _specs[1].H),
            Lang.F("低配（{0}×{1}）—— 最流畅，字会变糊", "Low ({0}×{1}) — fastest, softer text", _specs[2].W, _specs[2].H),
        };

        _radios = new RadioButton[3];
        for (int i = 0; i < 3; i++)
        {
            var rb = new RadioButton
            {
                AutoSize = true,
                Text = texts[i],
                Location = new Point(8, 8 + i * 28),
                ForeColor = Theme.Text,
                BackColor = Color.Transparent,
                UseMnemonic = false,
            };
            int idx = i;
            rb.CheckedChanged += (_, _) => { if (rb.Checked && !_busy) ShowSelectionStatus(); };
            _radios[i] = rb;
            _choices.Controls.Add(rb);
        }

        _custom = new RadioButton
        {
            AutoSize = true,
            Text = Lang.T("自定义（宽 × 高）", "Custom (W × H)"),
            Location = new Point(8, 101),
            Font = Theme.UiFont,
            ForeColor = Theme.Text,
            BackColor = Color.Transparent,
            UseMnemonic = false,
        };
        // 自定义那一行按实际字宽顺排：高 DPI 下字体比 96DPI 大一圈，写死坐标会把“像素”提示裁掉
        int customX = 8 + _custom.PreferredSize.Width + 10;
        _txtW = new TextBox
        {
            Location = new Point(customX, 99),
            Width = 62,
            TextAlign = HorizontalAlignment.Center,
            BackColor = Theme.ControlBack,
            ForeColor = Theme.Text,
            BorderStyle = BorderStyle.FixedSingle,
        };
        var times = new Label
        {
            Text = "×",
            AutoSize = true,
            Font = Theme.UiFont,
            ForeColor = Theme.TextDim,
            UseMnemonic = false,
        };
        times.Location = new Point(_txtW.Right + 7, 101);
        _txtH = new TextBox
        {
            Location = new Point(_txtW.Right + 7 + times.PreferredSize.Width + 7, 99),
            Width = 62,
            TextAlign = HorizontalAlignment.Center,
            BackColor = Theme.ControlBack,
            ForeColor = Theme.Text,
            BorderStyle = BorderStyle.FixedSingle,
        };
        var px = new Label
        {
            Text = Lang.T("像素", "px"),
            AutoSize = true,
            Font = Theme.UiFont,
            ForeColor = Theme.TextDim,
            UseMnemonic = false,
        };
        px.Location = new Point(_txtH.Right + 10, 101);
        _choices.Controls.AddRange(new Control[] { _custom, _txtW, times, _txtH, px });

        SyncSelection(curW, curH);

        _txtW.TextChanged += CustomEdited;
        _txtH.TextChanged += CustomEdited;
        _choices.ResumeLayout(true);
    }

    /// <summary>把选中项同步成指定分辨率（首次构建时填自定义框，应用/恢复后刷新选中项）。</summary>
    private void SyncSelection(int curW, int curH)
    {
        _suppressCustom = true;
        _txtW.Text = curW.ToString();
        _txtH.Text = curH.ToString();
        _suppressCustom = false;
        int match = -1;
        for (int i = 0; i < _specs.Length; i++)
            if (_specs[i].W == curW && _specs[i].H == curH) { match = i; break; }
        if (match >= 0) _radios[match].Checked = true;
        else _custom.Checked = true;
    }

    private void CustomEdited(object? sender, EventArgs e)
    {
        if (_suppressCustom || _busy) return;
        _custom.Checked = true;
        ShowSelectionStatus();
    }

    private int SelectedIndex()
    {
        for (int i = 0; i < _radios.Length; i++)
            if (_radios[i].Checked) return i;
        return 3;
    }

    private void ShowSelectionStatus()
    {
        if (!_hasState) return;
        int sel = SelectedIndex();
        if (sel < 3)
        {
            SetStatus(Lang.F("将改成 {0}×{1}", "Will change to {0}×{1}", _specs[sel].W, _specs[sel].H));
        }
        else if (int.TryParse(_txtW.Text.Trim(), out int w) && int.TryParse(_txtH.Text.Trim(), out int h))
        {
            SetStatus(Lang.F("将改成 {0}×{1}", "Will change to {0}×{1}", w, h));
        }
        else SetStatus(Lang.T("自定义：请填宽和高的像素数。", "Custom: enter width and height in pixels."));
    }

    private void SetStatus(string text) { if (!IsDisposed) _status.Text = text; }

    /// <summary>目标密度：以出厂密度为基准按画面缩放比例的几何平均同步缩放，界面元素物理大小基本不变。</summary>
    private int ComputeDensity(int w, int h)
    {
        double baseDensity = _cfg.ResBaseDensityOverride > 0 ? _cfg.ResBaseDensityOverride : _physDensity;
        double scale = Math.Sqrt((w / (double)_physW) * (h / (double)_physH));
        return Math.Max(72, (int)Math.Round(baseDensity * scale));
    }

    private static bool AdbOk(AdbResult r)
    {
        string text = r.StdOut + " " + r.StdErr;
        return r.Ok
            && !text.Contains("Error", StringComparison.OrdinalIgnoreCase)
            && !text.Contains("Exception", StringComparison.OrdinalIgnoreCase)
            && !text.Contains("Unknown command", StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>
    /// 让新分辨率的画面真正铺满整屏：AYANEO 桌面（com.ayaneo.home）在 wm size/density 变化后
    /// 不会按新尺寸重画，掌机自己的屏幕上只剩左上角一小块有画面（实测系统设置等其它应用显示正常，
    /// 灭屏/亮屏、旋转、重启 SurfaceFlinger 都没用，只有结束桌面进程让它重新起来才恢复，不用重启整机）。
    /// 做法：解析默认桌面包名 → 结束桌面进程 → 若前台正是桌面，按 Home 键让它按新分辨率重新拉起。
    /// </summary>
    private async Task RefreshDisplayLayoutAsync()
    {
        var res = await Task.Run(() => _adb.Shell(_serial,
            "cmd package resolve-activity --brief -a android.intent.action.MAIN -c android.intent.category.HOME", 6000));
        string pkg = "";
        foreach (var raw in res.StdOut.Split('\n'))
        {
            var line = raw.Trim();
            if (line.StartsWith("priority=", StringComparison.Ordinal)) continue;
            int slash = line.IndexOf('/');
            if (slash > 0) { pkg = line[..slash]; break; }
        }
        if (pkg.Length == 0) pkg = "com.ayaneo.home";   // 解析失败时按这台机器的桌面兜底

        var focus = await Task.Run(() => _adb.Shell(_serial, "dumpsys window | grep mCurrentFocus", 6000));
        bool homeInFront = focus.StdOut.Contains(pkg, StringComparison.Ordinal);
        await Task.Run(() => _adb.Shell(_serial, $"am force-stop {pkg}", 6000));

        // 前台不是桌面（比如在玩游戏）就别抢焦点，只把桌面进程重启掉，等下次回桌面就是好的
        if (!homeInFront) return;

        await Task.Delay(400);
        await Task.Run(() => _adb.Shell(_serial, "input keyevent 3", 6000));   // HOME：重新拉起桌面
        for (int i = 0; i < 10; i++)
        {
            await Task.Delay(400);
            var f = await Task.Run(() => _adb.Shell(_serial, "dumpsys window | grep mCurrentFocus", 5000));
            if (f.StdOut.Contains(pkg, StringComparison.Ordinal)) break;
        }
        await Task.Delay(400);
    }

    private async Task OnApplyAsync()
    {
        if (_busy || !_hasState) return;
        int sel = SelectedIndex();
        int targetW, targetH;
        if (sel < 3)
        {
            targetW = _specs[sel].W;
            targetH = _specs[sel].H;
        }
        else
        {
            if (!int.TryParse(_txtW.Text.Trim(), out targetW) || !int.TryParse(_txtH.Text.Trim(), out targetH) ||
                targetW < 240 || targetH < 240 || targetW > 3840 || targetH > 3840)
            {
                Notice.Show(this,
                    Lang.T("自定义分辨率要填两个数字（宽和高，单位像素），范围 240 到 3840。\n例如：960 和 1440。",
                           "Custom resolution needs two numbers (width and height in pixels), each between 240 and 3840.\nFor example: 960 and 1440."),
                    Lang.T("掌机输出分辨率", "Device output resolution"), MessageBoxButtons.OK, MessageBoxIcon.Information);
                return;
            }
        }

        int curW = _overW ?? _physW, curH = _overH ?? _physH;
        if (targetW == curW && targetH == curH)
        {
            SetStatus(Lang.T("当前已经是这个分辨率，不用改。", "Already at this resolution."));
            return;
        }

        var ans = Notice.YesNo(this, Lang.T("掌机输出分辨率", "Device output resolution"),
            Lang.F("把掌机分辨率改成 {0}×{1}？\n\n掌机会黑一下（几秒）再恢复，投屏会自动跟着变。\n想变回原样，回到这里点「恢复原始」。",
                   "Change the device resolution to {0}×{1}?\n\nThe device blinks briefly and the stream follows automatically.\nTo undo, open this dialog again and click \"Restore original\".", targetW, targetH),
            Lang.T("应用", "Apply"), Lang.T("取消", "Cancel"));
        if (ans != DialogResult.Yes) return;

        int density = ComputeDensity(targetW, targetH);
        SetBusy(true);
        SetStatus(Lang.T("正在应用…", "Applying…"));
        var (r1, r2) = await Task.Run(() =>
        {
            var a = _adb.Shell(_serial, $"wm size {targetW}x{targetH}", 8000);
            var b = a.Ok ? _adb.Shell(_serial, $"wm density {density}", 8000) : a;
            return (a, b);
        });

        if (!AdbOk(r1) || !AdbOk(r2))
        {
            string err = (r1.StdOut + " " + r1.StdErr + " " + r2.StdOut + " " + r2.StdErr).Trim();
            _status.Text = Lang.T("修改失败。", "Failed to apply.");
            Notice.Show(this, Lang.T("掌机没有接受这个分辨率。\n\n", "The device did not accept this resolution.\n\n") + err,
                Lang.T("掌机输出分辨率", "Device output resolution"), MessageBoxButtons.OK, MessageBoxIcon.Warning);
            SetBusy(false);
            return;
        }

        Logger.I($"掌机分辨率已改为 {targetW}x{targetH}，密度 {density}");
        await Task.Delay(400);
        await RefreshDisplayLayoutAsync();
        await Task.Delay(300);   // 给系统一点时间重组显示，再读回当前值
        await ReloadAsync(first: false);
        SetStatus(Lang.F("已设为 {0}×{1}。", "Set to {0}×{1}.", targetW, targetH));
    }

    private async Task OnRestoreAsync()
    {
        if (_busy || !_hasState) return;
        int baseOverride = _cfg.ResBaseSerial == _serial ? _cfg.ResBaseDensityOverride : (_overDensity ?? 0);
        bool alreadyNative = _overW == null && _overH == null &&
                             (_overDensity == null ? baseOverride <= 0 : _overDensity == (baseOverride > 0 ? baseOverride : 0));
        if (alreadyNative)
        {
            SetStatus(Lang.F("现在就是原始分辨率 {0}×{1}。", "Already at the native resolution {0}×{1}.", _physW, _physH));
            return;
        }

        var ans = Notice.YesNo(this, Lang.T("恢复原始分辨率", "Restore original resolution"),
            Lang.F("恢复掌机出厂分辨率 {0}×{1}？\n\n掌机会黑一下（几秒），投屏会自动跟着变。",
                   "Restore the factory resolution {0}×{1}?\n\nThe device blinks briefly and the stream follows automatically.", _physW, _physH),
            Lang.T("恢复原始", "Restore"), Lang.T("取消", "Cancel"));
        if (ans != DialogResult.Yes) return;

        string densityCmd = baseOverride > 0 ? $"wm density {baseOverride}" : "wm density reset";
        SetBusy(true);
        SetStatus(Lang.T("正在恢复…", "Restoring…"));
        var (r1, r2) = await Task.Run(() =>
        {
            var a = _adb.Shell(_serial, "wm size reset", 8000);
            var b = a.Ok ? _adb.Shell(_serial, densityCmd, 8000) : a;
            return (a, b);
        });

        if (!AdbOk(r1) || !AdbOk(r2))
        {
            string err = (r1.StdOut + " " + r1.StdErr + " " + r2.StdOut + " " + r2.StdErr).Trim();
            _status.Text = Lang.T("恢复失败。", "Failed to restore.");
            Notice.Show(this, Lang.T("没能恢复原始分辨率。\n\n", "Could not restore the original resolution.\n\n") + err,
                Lang.T("掌机输出分辨率", "Device output resolution"), MessageBoxButtons.OK, MessageBoxIcon.Warning);
            SetBusy(false);
            return;
        }

        Logger.I($"掌机分辨率已恢复原始 {_physW}x{_physH}");
        await Task.Delay(400);
        await RefreshDisplayLayoutAsync();
        await Task.Delay(300);
        await ReloadAsync(first: false);
        SetStatus(Lang.F("已恢复原始分辨率 {0}×{1}。", "Restored the native resolution {0}×{1}.", _physW, _physH));
    }
}
