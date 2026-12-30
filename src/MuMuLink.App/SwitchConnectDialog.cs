using System.Drawing.Drawing2D;
using MuMuLink.Core.Switch;
using MuMuLink.Core.Utils;

namespace MuMuLink.App;

/// <summary>
/// 「连接 → 连接 Switch」弹窗：上半部分直接内嵌图文教程（SwitchGuideView，11 步、可翻页、
/// 自带防火墙一键放行），下半部分是纯操作区：自动列出局域网里找到的 Switch（UDP 19999 广播），
/// 找不到也可以手动填 IP。
/// 所有文字高度、控件坐标都按当前字体/DPI 实测后动态排版（AutoScaleMode.None + 高 DPI 时
/// 写死像素尺寸会把文字截断/叠在一起）。
/// </summary>
internal static class SwitchConnectDialog
{
    private static int MeasureH(string text, Font font, int width) =>
        TextRenderer.MeasureText(text, font, new Size(Math.Max(48, width), 0),
            TextFormatFlags.WordBreak | TextFormatFlags.NoPadding).Height;

    public static SysDvrDevice? Show(IWin32Window owner, string? initIp)
    {
        SysDvrDevice? result = null;
        const int W = 900, padX = 24, barH = 54;
        int contentW = W - padX * 2; // 852，和图文教程同宽

        // ---- 窗口内大标题 ----
        var lblTitle = new Label
        {
            Text = Lang.T("连接 Switch", "Connect Switch"),
            Font = new Font(Theme.UiFont.FontFamily, 13.5f, FontStyle.Bold),
            ForeColor = Theme.Text,
            AutoSize = true,
            UseMnemonic = false,
        };

        // ---- 图文教程（内嵌：翻页、防火墙放行都在里面）----
        var guide = new SwitchGuideView();
        var divider = new Panel { Size = new Size(contentW, 1), BackColor = Theme.Line };

        // ---- 设备区 ----
        var lblFound = new Label
        {
            Text = Lang.T("局域网里的 Switch", "Switch on your local network"),
            Font = new Font(Theme.UiFont.FontFamily, 9f, FontStyle.Bold),
            ForeColor = Theme.Text,
            AutoSize = true,
            UseMnemonic = false,
        };

        string txtSearching = Lang.T("正在搜索局域网里的 Switch…", "Searching for the Switch on the local network…");
        string txtSearchingShort = Lang.T("正在搜索…", "Searching…");
        string txtFound = Lang.T("找到 {0} 台 Switch，选中后点「连接」", "Found {0} Switch device(s) — select one and click Connect");
        string txtNone = Lang.T(
            "没搜到 Switch：对照上面的图文教程查一遍（TCP 桥接、同一个 Wi-Fi）；多半是防火墙拦了，翻到第 9 步点「一键放行防火墙」；也可以直接填下面的 IP —— Switch 的 IP 在「设置 → 互联网 → 互联网设置」里看。",
            "Nothing found: check the guide above (TCP Bridge, same Wi-Fi); most likely the firewall — open step 9 and click \"Allow in firewall\"; or type the IP below — find it on the Switch under System Settings → Internet → Internet Settings.");
        string txtFail = Lang.T(
            "自动搜索用不了（可能官方 SysDVR 客户端正开着占住了 19999 端口，或被防火墙拦了），请直接填下面的 IP。",
            "Auto-discovery is unavailable (the official SysDVR client may be holding port 19999, or the firewall is blocking it). Please type the IP below.");

        // 状态文字长度会变（搜索中 / 找到 / 没搜到），按最长的一条预留高度，变化时下方控件不跳动
        int statusH = Math.Max(MeasureH(txtSearching, Theme.UiFont, contentW), MeasureH(txtNone, Theme.UiFont, contentW));
        statusH = Math.Max(statusH, MeasureH(txtFail, Theme.UiFont, contentW));
        statusH = Math.Max(statusH, MeasureH(Lang.F(txtFound, txtFound, 9), Theme.UiFont, contentW)) + 4;

        var devList = new DeviceList { Width = contentW, EmptyLabel = txtSearchingShort };
        var status = new Label
        {
            Text = txtSearching,
            Font = Theme.UiFont,
            AutoSize = false,
            Size = new Size(contentW, statusH),
            ForeColor = Theme.TextDim,
            UseMnemonic = false,
        };

        // ---- 手动填 IP 行 ----
        const string ipLabel = "Switch IP";
        int lblIpW = TextRenderer.MeasureText(ipLabel, Theme.UiFont).Width;
        var lblIp = new Label
        {
            Text = ipLabel,
            Font = Theme.UiFont,
            AutoSize = true,
            ForeColor = Theme.TextDim,
            UseMnemonic = false,
        };
        var txtIp = new TextBox
        {
            Text = initIp ?? "",
            PlaceholderText = Lang.T("例如 192.168.1.50", "e.g. 192.168.1.50"),
            BackColor = Theme.FieldBack,
            ForeColor = Theme.Text,
            BorderStyle = BorderStyle.FixedSingle,
            Font = Theme.UiFont,
        };
        string refreshText = Lang.T("重新搜索", "Search again");
        int refreshW = Math.Max(96, TextRenderer.MeasureText(refreshText, Theme.UiFont).Width + 28);
        var refresh = Theme.MakeButton(refreshText, refreshW);
        refresh.DialogResult = DialogResult.None;
        int rowH = Math.Max(Math.Max(txtIp.PreferredHeight, refresh.Height), lblIp.PreferredSize.Height);

        // ---- 底部按钮条 ----
        int clientH = 560;
        using var f = new Form
        {
            Text = Lang.T("连接 Switch", "Connect Switch"),
            FormBorderStyle = FormBorderStyle.FixedDialog,
            StartPosition = FormStartPosition.CenterParent,
            ClientSize = new Size(W, clientH),
            MaximizeBox = false,
            MinimizeBox = false,
            ShowIcon = false,
            ShowInTaskbar = false,
            BackColor = Theme.WindowBack,
            ForeColor = Theme.Text,
            Font = Theme.UiFont,
            AutoScaleMode = AutoScaleMode.None,
            KeyPreview = true,
        };

        var bar = new Panel { Size = new Size(W, barH), BackColor = Theme.BarBack };
        bar.Paint += (_, e) =>
        {
            using var pen = new Pen(Theme.Line);
            e.Graphics.DrawLine(pen, 0, 0, bar.Width, 0);
        };
        string connectText = Lang.T("连接", "Connect");
        string cancelText = Lang.T("取消", "Cancel");
        int connectW = Math.Max(96, TextRenderer.MeasureText(connectText, Theme.UiFont).Width + 30);
        int cancelW = Math.Max(88, TextRenderer.MeasureText(cancelText, Theme.UiFont).Width + 30);
        var connect = Theme.MakeButton(connectText, connectW, true);
        connect.DialogResult = DialogResult.None;
        var cancel = Theme.MakeButton(cancelText, cancelW);
        cancel.DialogResult = DialogResult.Cancel;
        int btnY = (barH - connect.Height) / 2;
        cancel.Location = new Point(W - padX - cancelW, btnY);
        connect.Location = new Point(cancel.Location.X - 10 - connectW, btnY);
        bar.Controls.AddRange(new Control[] { connect, cancel });

        f.Controls.AddRange(new Control[] { lblTitle, guide, divider, lblFound, devList, status, lblIp, txtIp, refresh, bar });
        f.AcceptButton = connect;
        f.CancelButton = cancel;
        Theme.DarkTitleBar(f);

        // 从上到下的动态排版；设备数量变化时（列表增高）整体重排，窗口跟着长高
        void Layout()
        {
            int y = 16;
            lblTitle.Location = new Point(padX, y);
            y += lblTitle.PreferredSize.Height + 4;

            guide.Location = new Point(padX, y);
            y += guide.Height + 14;

            divider.Location = new Point(padX, y);
            y += divider.Height + 12;

            lblFound.Location = new Point(padX, y);
            y += lblFound.PreferredSize.Height + 6;

            devList.Location = new Point(padX, y);
            y += devList.Height + 6;

            status.Location = new Point(padX, y);
            y += statusH + 10;

            int refreshX = W - padX - refreshW;
            int ipX = padX + lblIpW + 10;
            lblIp.Location = new Point(padX, y + (rowH - lblIp.PreferredSize.Height) / 2);
            txtIp.Location = new Point(ipX, y + (rowH - txtIp.PreferredHeight) / 2);
            txtIp.Width = Math.Max(140, refreshX - 10 - ipX);
            refresh.Location = new Point(refreshX, y + (rowH - refresh.Height) / 2);
            y += rowH + 18;

            bar.Location = new Point(0, y);
            f.ClientSize = new Size(W, y + barH);
        }
        Layout();

        // ---- 局域网自动发现 ----
        var scanner = new SysDvrScanner();
        void SetStatus(string text) { try { if (!f.IsDisposed) status.Text = text; } catch { } }

        devList.Picked += dev =>
        {
            if (!f.IsDisposed) txtIp.Text = dev.Host;
        };
        devList.Activated += _ => TryConnect();

        void AddDevice(SysDvrDevice dev)
        {
            if (f.IsDisposed) return;
            if (!devList.Add(dev)) return;
            SetStatus(Lang.F(txtFound, txtFound, devList.Items.Count));
            Layout();
        }

        scanner.DeviceFound += dev =>
        {
            try { f.BeginInvoke(() => AddDevice(dev)); } catch { }
        };
        scanner.Failed += msg =>
        {
            try
            {
                f.BeginInvoke(() =>
                {
                    Logger.W("SysDVR 自动搜索不可用: " + msg);
                    devList.EmptyLabel = Lang.T("没搜到，请直接填 IP", "Not found — type the IP below");
                    SetStatus(txtFail);
                });
            }
            catch { }
        };

        void StartScan()
        {
            devList.ClearItems();
            devList.EmptyLabel = txtSearchingShort;
            SetStatus(txtSearching);
            Layout();
            scanner.Start();
        }

        var tipTimer = new System.Windows.Forms.Timer { Interval = 5000 };
        tipTimer.Tick += (_, _) =>
        {
            tipTimer.Stop();
            if (devList.Items.Count == 0 && !f.IsDisposed)
            {
                devList.EmptyLabel = Lang.T("还没找到 Switch", "No Switch found yet");
                SetStatus(txtNone);
            }
        };

        void TryConnect()
        {
            string raw = txtIp.Text.Trim();
            // 容忍用户把端口写进 IP 框（1.2.3.4:9911），自动拆出 IP
            int colon = raw.IndexOf(':');
            if (colon > 0) { raw = raw[..colon].Trim(); txtIp.Text = raw; }

            SysDvrDevice? picked = null;
            foreach (var d in devList.Items)
            {
                if (d.Host == raw) { picked = d; break; }
            }

            if (picked == null)
            {
                var parts = raw.Split('.');
                if (raw.Length == 0 || parts.Length != 4 || !parts.All(x => byte.TryParse(x, out _)))
                {
                    Notice.Show(f,
                        Lang.T(
                            "IP 地址不对。\n\n应该是四段数字，中间用点隔开，例如 192.168.1.50。\n（在 Switch 的「设置 → 互联网 → 互联网设置」里能看到它的 IP）",
                            "Invalid IP address.\n\nIt should be four numbers separated by dots, e.g. 192.168.1.50.\n(Find the Switch IP under System Settings → Internet → Internet Settings)"),
                        Lang.T("连接 Switch", "Connect Switch"), MessageBoxButtons.OK, MessageBoxIcon.Information);
                    txtIp.Focus();
                    return;
                }
                picked = SysDvrDevice.Manual(raw);
            }
            else if (!picked.IsProtocolSupported)
            {
                Notice.Show(f,
                    Lang.T(
                        $"Switch 上的 SysDVR 协议版本是 {picked.Protocol}，本程序只支持 02 / 03。\n\n请把 Switch 上的 SysDVR 更新到 6.x 再试。",
                        $"The Switch runs SysDVR protocol {picked.Protocol}; only 02 / 03 are supported.\n\nPlease update SysDVR on the Switch to 6.x."),
                    Lang.T("连接 Switch", "Connect Switch"), MessageBoxButtons.OK, MessageBoxIcon.Information);
                return;
            }

            result = picked;
            f.DialogResult = DialogResult.OK;
        }

        connect.Click += (_, _) => TryConnect();
        refresh.Click += (_, _) => { tipTimer.Stop(); tipTimer.Start(); StartScan(); };

        // 教程里放行了防火墙：重新搜一遍（规则还没加好时发的搜索包已经被拦掉了）
        guide.FirewallChanged += () =>
        {
            if (f.IsDisposed) return;
            tipTimer.Stop();
            tipTimer.Start();
            StartScan();
        };

        // ← → 翻教程步骤；焦点在 IP 输入框里时不抢方向键（要移动光标）
        f.KeyDown += (_, e) =>
        {
            if (txtIp.Focused) return;
            if (e.KeyCode == Keys.Left) { guide.Prev(); e.Handled = true; }
            else if (e.KeyCode == Keys.Right) { guide.Next(); e.Handled = true; }
        };

        f.Shown += (_, _) =>
        {
            StartScan();
            tipTimer.Start();
            txtIp.Focus();
        };
        f.FormClosed += (_, _) =>
        {
            tipTimer.Stop();
            tipTimer.Dispose();
            scanner.Stop();
        };

        if (f.ShowDialog(owner) != DialogResult.OK) return null;
        return result;
    }

    /// <summary>
    /// 局域网设备列表：深色自绘，每台一行（绿点 + 设备信息），点一下选中，双击直接连接；
    /// 一台都没有时居中显示一句灰色占位（EmptyLabel）。不用 ListBox：系统的选中色、边框
    /// 和写死的行高在高 DPI 深色界面里都不好控。
    /// </summary>
    private sealed class DeviceList : Control
    {
        private const int Pad = 3;
        private const int MaxRows = 3;
        private readonly List<SysDvrDevice> _items = new();
        private readonly int _rowH;
        private int _selected = -1;
        private string _empty = "";

        public event Action<SysDvrDevice>? Picked;
        public event Action<SysDvrDevice>? Activated;

        public IReadOnlyList<SysDvrDevice> Items => _items;
        public SysDvrDevice? Selected => _selected >= 0 && _selected < _items.Count ? _items[_selected] : null;

        public string EmptyLabel
        {
            get => _empty;
            set { _empty = value; Invalidate(); }
        }

        public DeviceList()
        {
            SetStyle(ControlStyles.UserPaint | ControlStyles.AllPaintingInWmPaint |
                     ControlStyles.OptimizedDoubleBuffer | ControlStyles.ResizeRedraw |
                     ControlStyles.StandardClick | ControlStyles.StandardDoubleClick, true);
            Font = Theme.UiFont;
            BackColor = Theme.FieldBack;
            _rowH = TextRenderer.MeasureText("Ag国", Theme.UiFont).Height + 18;
            Height = _rowH + Pad * 2;
        }

        public bool Add(SysDvrDevice dev)
        {
            foreach (var x in _items) if (x.Host == dev.Host) return false;
            _items.Add(dev);
            ResizeToItems();
            if (_selected < 0)
            {
                _selected = 0;
                Picked?.Invoke(dev);
            }
            Invalidate();
            return true;
        }

        public void ClearItems()
        {
            _items.Clear();
            _selected = -1;
            ResizeToItems();
            Invalidate();
        }

        private void ResizeToItems()
        {
            int rows = Math.Clamp(_items.Count, 1, MaxRows);
            int h = rows * _rowH + Pad * 2;
            if (Height != h) Height = h;
        }

        protected override void OnMouseDown(MouseEventArgs e)
        {
            base.OnMouseDown(e);
            if (e.Button != MouseButtons.Left) return;
            int idx = (e.Y - Pad) / _rowH;
            if (idx >= 0 && idx < _items.Count && idx < MaxRows && _selected != idx)
            {
                _selected = idx;
                Invalidate();
                Picked?.Invoke(_items[idx]);
            }
        }

        protected override void OnMouseDoubleClick(MouseEventArgs e)
        {
            base.OnMouseDoubleClick(e);
            if (Selected != null) Activated?.Invoke(Selected);
        }

        protected override void OnMouseMove(MouseEventArgs e)
        {
            base.OnMouseMove(e);
            int idx = (e.Y - Pad) / _rowH;
            bool over = idx >= 0 && idx < _items.Count && idx < MaxRows;
            var want = over ? Cursors.Hand : Cursors.Default;
            if (Cursor != want) Cursor = want;
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            var g = e.Graphics;
            g.SmoothingMode = SmoothingMode.AntiAlias;
            g.Clear(Theme.ParentBack(this));
            var r = new Rectangle(0, 0, Width - 1, Height - 1);
            using (var path = Theme.RoundedPath(r, 6))
            using (var bg = new SolidBrush(Theme.FieldBack))
            using (var edge = new Pen(Theme.Line))
            {
                g.FillPath(bg, path);
                g.DrawPath(edge, path);
            }

            if (_items.Count == 0)
            {
                TextRenderer.DrawText(g, _empty, Theme.UiFont, r, Theme.TextDim,
                    TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter |
                    TextFormatFlags.NoPrefix | TextFormatFlags.EndEllipsis);
                return;
            }

            int rows = Math.Min(_items.Count, MaxRows);
            for (int i = 0; i < rows; i++)
            {
                var row = new Rectangle(Pad, Pad + i * _rowH, Width - Pad * 2 - 1, _rowH - 2);
                bool sel = i == _selected;
                if (sel)
                {
                    var rr = Rectangle.Inflate(row, -1, 0);
                    using var sp = Theme.RoundedPath(rr, 4);
                    using var sb = new SolidBrush(Color.FromArgb(40, Theme.Accent));
                    using var se = new Pen(Color.FromArgb(150, Theme.Accent));
                    g.FillPath(sb, sp);
                    g.DrawPath(se, sp);
                }
                const int dot = 8;
                var dotR = new Rectangle(row.X + 12, row.Y + (row.Height - dot) / 2, dot, dot);
                using (var db = new SolidBrush(Theme.Value)) g.FillEllipse(db, dotR);
                int tx = dotR.Right + 10;
                TextRenderer.DrawText(g, _items[i].ToString(), Theme.UiFont,
                    new Rectangle(tx, row.Y, row.Right - tx - 8, row.Height),
                    sel ? Color.White : Theme.Text,
                    TextFormatFlags.VerticalCenter | TextFormatFlags.Left |
                    TextFormatFlags.EndEllipsis | TextFormatFlags.NoPrefix);
            }
        }
    }
}
