using System.Drawing.Drawing2D;
using MuMuLink.Core.Adb;

namespace MuMuLink.App;

/// <summary>「有线/无线连接」弹窗的返回动作。</summary>
internal enum AndroidConnectAction { WiredDevice, WirelessAddress, WirelessEnableViaUsb }

internal sealed class AndroidConnectResult
{
    public AndroidConnectAction Action;
    public AdbDevice? Device;      // 有线：选中的 USB 设备
    public string? Host;           // 无线：要连接的地址
    public int Port;
}

/// <summary>
/// 「连接 → 有线连接 / 无线连接」弹窗：上半部分内嵌图文教程（AndroidGuideView），
/// 下半部分是纯操作区——自动列出可选设备，选中后点「连接」；无线还能手填地址或用数据线一键开通。
/// 所有文字高度、控件坐标都按当前字体/DPI 实测动态排版（仿 SwitchConnectDialog）。
/// </summary>
internal static class AndroidConnectDialog
{
    private sealed record Row(string Label, AdbDevice? Device, string? Host, int Port);

    private static int MeasureH(string text, Font font, int width) =>
        TextRenderer.MeasureText(text, font, new Size(Math.Max(48, width), 0),
            TextFormatFlags.WordBreak | TextFormatFlags.NoPadding).Height;

    public static AndroidConnectResult? Show(IWin32Window owner, AndroidGuideMode mode,
        Func<List<AdbDevice>> listDevices,
        Func<List<AdbService>>? scanMdns,
        string? initIp, int initPort)
    {
        bool wired = mode == AndroidGuideMode.Wired;
        AndroidConnectResult? result = null;
        const int W = 900, padX = 24, barH = 54;
        int contentW = W - padX * 2; // 852

        var lblTitle = new Label
        {
            Text = wired ? Lang.T("有线连接", "Connect via USB") : Lang.T("无线连接", "Connect over Wi-Fi"),
            Font = new Font(Theme.UiFont.FontFamily, 13.5f, FontStyle.Bold),
            ForeColor = Theme.Text,
            AutoSize = true,
            UseMnemonic = false,
        };

        var guide = new AndroidGuideView(mode);
        var divider = new Panel { Size = new Size(contentW, 1), BackColor = Theme.Line };

        var lblFound = new Label
        {
            Text = wired ? Lang.T("插着的掌机", "Plugged-in devices") : Lang.T("可以无线连接的掌机", "Devices reachable over Wi-Fi"),
            Font = new Font(Theme.UiFont.FontFamily, 9f, FontStyle.Bold),
            ForeColor = Theme.Text,
            AutoSize = true,
            UseMnemonic = false,
        };

        string txtSearching = wired
            ? Lang.T("正在查找插着的掌机…", "Looking for plugged-in devices…")
            : Lang.T("正在搜索局域网里的掌机…", "Searching for devices on the local network…");
        string txtSearchingShort = Lang.T("正在查找…", "Searching…");
        string txtFound = wired
            ? Lang.T("找到 {0} 台掌机，选中后点「连接」", "Found {0} device(s) — select one and click Connect")
            : Lang.T("找到 {0} 个可连地址，选中后点「连接」", "Found {0} address(es) — select one and click Connect");
        string txtNone = wired
            ? Lang.T(
                "没找到掌机：对照上面的图文教程查一遍（数据线、开发者选项、USB 调试、弹窗点允许），弄好后点「刷新」。",
                "No device found: check the guide above (data cable, Developer options, USB debugging, tap Allow), then click Refresh.")
            : Lang.T(
                "没搜到无线设备：可以先点「用数据线开通并连接」（插线让程序自动开通+搜索+连接），或对照教程手动填「IP:端口」。",
                "Nothing found over Wi-Fi: click \"Enable over USB and connect\" (plug in and let the app do everything), or type an \"IP:port\" per the guide.");

        int statusH = Math.Max(MeasureH(txtSearching, Theme.UiFont, contentW), MeasureH(txtNone, Theme.UiFont, contentW));
        statusH = Math.Max(statusH, MeasureH(Lang.F(txtFound, txtFound, 9), Theme.UiFont, contentW)) + 4;

        var devList = new RowList { Width = contentW, EmptyLabel = txtSearchingShort };
        var status = new Label
        {
            Text = txtSearching,
            Font = Theme.UiFont,
            AutoSize = false,
            Size = new Size(contentW, statusH),
            ForeColor = Theme.TextDim,
            UseMnemonic = false,
        };

        // ---- 无线：手填 IP:端口 行 ----
        const string addrLabel = "IP:端口";
        int lblIpW = wired ? 0 : TextRenderer.MeasureText(addrLabel, Theme.UiFont).Width;
        var lblIp = new Label
        {
            Text = addrLabel,
            Font = Theme.UiFont,
            AutoSize = true,
            ForeColor = Theme.TextDim,
            UseMnemonic = false,
            Visible = !wired,
        };
        var txtIp = new TextBox
        {
            Text = string.IsNullOrEmpty(initIp) ? "" : (initPort > 0 && initPort != 5555 ? $"{initIp}:{initPort}" : initIp),
            PlaceholderText = Lang.T("例如 192.168.1.23:5555", "e.g. 192.168.1.23:5555"),
            BackColor = Theme.FieldBack,
            ForeColor = Theme.Text,
            BorderStyle = BorderStyle.FixedSingle,
            Font = Theme.UiFont,
            Visible = !wired,
        };

        string refreshText = Lang.T("刷新", "Refresh");
        int refreshW = Math.Max(88, TextRenderer.MeasureText(refreshText, Theme.UiFont).Width + 28);
        var refresh = Theme.MakeButton(refreshText, refreshW);
        refresh.DialogResult = DialogResult.None;
        int rowH = wired ? 0 : Math.Max(txtIp.PreferredHeight, Math.Max(refresh.Height, lblIp.PreferredSize.Height));

        using var f = new Form
        {
            Text = lblTitle.Text,
            FormBorderStyle = FormBorderStyle.FixedDialog,
            StartPosition = FormStartPosition.CenterParent,
            ClientSize = new Size(W, 560),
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

        string cancelText = Lang.T("取消", "Cancel");
        string connectText = Lang.T("连接", "Connect");
        string enableText = Lang.T("用数据线开通并连接", "Enable over USB and connect");
        int cancelW = Math.Max(88, TextRenderer.MeasureText(cancelText, Theme.UiFont).Width + 30);
        int connectW = Math.Max(96, TextRenderer.MeasureText(connectText, Theme.UiFont).Width + 30);
        int enableW = Math.Max(150, TextRenderer.MeasureText(enableText, Theme.UiFont).Width + 30);

        var cancel = Theme.MakeButton(cancelText, cancelW);
        cancel.DialogResult = DialogResult.Cancel;
        var connect = Theme.MakeButton(connectText, connectW, true);
        connect.DialogResult = DialogResult.None;
        Button? enable = null;
        if (!wired)
        {
            enable = Theme.MakeButton(enableText, enableW);
            enable.DialogResult = DialogResult.None;
        }

        int btnY = (barH - connect.Height) / 2;
        var barControls = new List<Control> { connect, cancel };
        cancel.Location = new Point(W - padX - cancelW, btnY);
        connect.Location = new Point(cancel.Location.X - 10 - connectW, btnY);
        if (enable != null)
        {
            enable.Location = new Point(connect.Location.X - 10 - enableW, btnY);
            barControls.Add(enable);
        }
        bar.Controls.AddRange(barControls.ToArray());

        var ctlList = new List<Control> { lblTitle, guide, divider, lblFound, devList, status, refresh, bar };
        if (!wired) { ctlList.Add(lblIp); ctlList.Add(txtIp); }
        f.Controls.AddRange(ctlList.ToArray());
        f.AcceptButton = connect;
        f.CancelButton = cancel;
        Theme.DarkTitleBar(f);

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

            if (!wired)
            {
                int refreshX = W - padX - refreshW;
                int ipX = padX + lblIpW + 10;
                lblIp.Location = new Point(padX, y + (rowH - lblIp.PreferredSize.Height) / 2);
                txtIp.Location = new Point(ipX, y + (rowH - txtIp.PreferredHeight) / 2);
                txtIp.Width = Math.Max(140, refreshX - 10 - ipX);
                refresh.Location = new Point(refreshX, y + (rowH - refresh.Height) / 2);
                y += rowH + 18;
            }
            else
            {
                refresh.Location = new Point(W - padX - refreshW, y);
                y += refresh.Height + 18;
            }

            bar.Location = new Point(0, y);
            f.ClientSize = new Size(W, y + barH);
        }
        Layout();

        void SetStatus(string text) { try { if (!f.IsDisposed) status.Text = text; } catch { } }

        devList.Picked += row =>
        {
            if (f.IsDisposed) return;
            if (row.Host != null) txtIp.Text = row.Port > 0 ? $"{row.Host}:{row.Port}" : row.Host;
        };
        devList.Activated += _ => TryConnect();

        bool AddRow(Row row)
        {
            if (f.IsDisposed) return false;
            if (!devList.Add(row)) return false;
            SetStatus(Lang.F(txtFound, txtFound, devList.Items.Count));
            Layout();
            return true;
        }

        void StartScan()
        {
            devList.ClearItems();
            devList.EmptyLabel = txtSearchingShort;
            SetStatus(txtSearching);
            Layout();
            System.Threading.Tasks.Task.Run(() =>
            {
                var rows = new List<Row>();
                List<AdbDevice> devs;
                try { devs = listDevices(); } catch { devs = new List<AdbDevice>(); }
                if (wired)
                {
                    foreach (var d in devs)
                        if (d.State == "device" && d.IsUsb)
                            rows.Add(new Row(d.ToString(), d, null, 0));
                }
                else
                {
                    foreach (var d in devs)
                        if (d.State == "device" && !d.IsUsb)
                        {
                            int c = d.Serial.LastIndexOf(':');
                            string host = c > 0 ? d.Serial[..c] : d.Serial;
                            int port = c > 0 && int.TryParse(d.Serial[(c + 1)..], out int p) ? p : 5555;
                            rows.Add(new Row($"{d.Model} ({d.Serial})", null, host, port));
                        }
                    if (scanMdns != null)
                    {
                        List<AdbService> svc;
                        try { svc = scanMdns(); } catch { svc = new List<AdbService>(); }
                        foreach (var s in svc)
                            rows.Add(new Row($"{s.Label} ({s.Address})", null, s.Host, s.Port));
                    }
                }
                try
                {
                    f.BeginInvoke(() =>
                    {
                        if (f.IsDisposed) return;
                        foreach (var r in rows) AddRow(r);
                        if (devList.Items.Count == 0) { devList.EmptyLabel = Lang.T("没有找到", "Nothing found"); SetStatus(txtNone); }
                    });
                }
                catch { }
            });
        }

        void TryConnect()
        {
            if (wired)
            {
                var sel = devList.Selected;
                if (sel?.Device == null)
                {
                    if (devList.Items.Count == 1 && devList.Items[0].Device != null) sel = devList.Items[0];
                    else
                    {
                        Notice.Show(f, Lang.T("请先在列表里选中一台掌机，再点「连接」。\n没找到设备就对照上面的图文教程查一遍，然后点「刷新」。",
                                             "Select a device in the list first, then click Connect.\nIf nothing is found, follow the guide above and click Refresh."),
                            Lang.T("有线连接", "Connect via USB"), MessageBoxButtons.OK, MessageBoxIcon.Information);
                        return;
                    }
                }
                result = new AndroidConnectResult { Action = AndroidConnectAction.WiredDevice, Device = sel.Device };
                f.DialogResult = DialogResult.OK;
                return;
            }

            // 无线：优先用列表选中项，其次解析输入框
            var picked = devList.Selected;
            if (picked != null && picked.Host != null)
            {
                result = new AndroidConnectResult { Action = AndroidConnectAction.WirelessAddress, Host = picked.Host, Port = picked.Port > 0 ? picked.Port : 5555 };
                f.DialogResult = DialogResult.OK;
                return;
            }

            string raw = txtIp.Text.Trim();
            int colon = raw.LastIndexOf(':');
            string host = raw; int port = initPort > 0 ? initPort : 5555;
            if (colon > 0) { host = raw[..colon].Trim(); if (!int.TryParse(raw[(colon + 1)..], out port)) port = 5555; }
            var parts = host.Split('.');
            if (host.Length == 0 || parts.Length != 4 || !parts.All(x => byte.TryParse(x, out _)))
            {
                Notice.Show(f, Lang.T("地址不对。\n\n应该是四段数字，中间用点隔开，可带端口，例如 192.168.1.23:5555。\n（掌机「无线调试」页面上的「IP 地址与端口」就是它）",
                                     "Invalid address.\n\nIt should be four numbers separated by dots, optionally with a port, e.g. 192.168.1.23:5555.\n(It's the \"IP address & port\" shown on the device's Wireless debugging page)"),
                    Lang.T("无线连接", "Connect over Wi-Fi"), MessageBoxButtons.OK, MessageBoxIcon.Information);
                txtIp.Focus();
                return;
            }
            result = new AndroidConnectResult { Action = AndroidConnectAction.WirelessAddress, Host = host, Port = port };
            f.DialogResult = DialogResult.OK;
        }

        connect.Click += (_, _) => TryConnect();
        refresh.Click += (_, _) => StartScan();
        if (enable != null)
        {
            enable.Click += (_, _) =>
            {
                result = new AndroidConnectResult { Action = AndroidConnectAction.WirelessEnableViaUsb };
                f.DialogResult = DialogResult.OK;
            };
        }

        f.KeyDown += (_, e) =>
        {
            if (txtIp.Focused) return;
            if (e.KeyCode == Keys.Left) { guide.Prev(); e.Handled = true; }
            else if (e.KeyCode == Keys.Right) { guide.Next(); e.Handled = true; }
        };

        f.Shown += (_, _) => StartScan();

        if (f.ShowDialog(owner) != DialogResult.OK) return null;
        return result;
    }

    // 设备/地址列表见下方 RowList

    /// <summary>
    /// 设备/地址列表：深色自绘，一行一条（绿点 + 文字），点一下选中，双击直接连接；
    /// 一条都没有时居中显示灰色占位（EmptyLabel）。和 SwitchConnectDialog.DeviceList 同风格。
    /// </summary>
    private sealed class RowList : Control
    {
        private const int Pad = 3;
        private const int MaxRows = 6;      // 最多显示 6 行；超出后列表高不变，用鼠标滚轮滚动
        private readonly List<Row> _items = new();
        private readonly int _rowH;
        private int _selected = -1;
        private int _top;                   // 第一个可见行的下标（滚动偏移）
        private string _empty = "";

        public event Action<Row>? Picked;
        public event Action<Row>? Activated;

        public IReadOnlyList<Row> Items => _items;
        public Row? Selected => _selected >= 0 && _selected < _items.Count ? _items[_selected] : null;

        public string EmptyLabel
        {
            get => _empty;
            set { _empty = value; Invalidate(); }
        }

        public RowList()
        {
            SetStyle(ControlStyles.UserPaint | ControlStyles.AllPaintingInWmPaint |
                     ControlStyles.OptimizedDoubleBuffer | ControlStyles.ResizeRedraw |
                     ControlStyles.StandardClick | ControlStyles.StandardDoubleClick, true);
            Font = Theme.UiFont;
            BackColor = Theme.FieldBack;
            _rowH = TextRenderer.MeasureText("Ag国", Theme.UiFont).Height + 18;
            Height = _rowH + Pad * 2;
        }

        public bool Add(Row row)
        {
            foreach (var x in _items)
            {
                if (x.Device != null && row.Device != null && x.Device.Serial == row.Device.Serial) return false;
                if (x.Host != null && row.Host != null && x.Host == row.Host && x.Port == row.Port) return false;
            }
            _items.Add(row);
            ResizeToItems();
            if (_selected < 0) { _selected = 0; Picked?.Invoke(row); }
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
            if (_top > MaxTop()) _top = MaxTop();
            if (_top < 0) _top = 0;
        }

        private int MaxTop() => Math.Max(0, _items.Count - MaxRows);

        /// <summary>把选中项滚入可见区。</summary>
        private void EnsureVisible(int idx)
        {
            if (idx < _top) _top = idx;
            else if (idx >= _top + MaxRows) _top = idx - MaxRows + 1;
            if (_top > MaxTop()) _top = MaxTop();
            if (_top < 0) _top = 0;
        }

        protected override void OnMouseWheel(MouseEventArgs e)
        {
            base.OnMouseWheel(e);
            if (_items.Count <= MaxRows) return;
            int next = _top + (e.Delta < 0 ? 1 : -1);
            next = Math.Clamp(next, 0, MaxTop());
            if (next != _top) { _top = next; Invalidate(); }
        }

        protected override void OnMouseDown(MouseEventArgs e)
        {
            base.OnMouseDown(e);
            if (e.Button != MouseButtons.Left) return;
            int idx = _top + (e.Y - Pad) / _rowH;
            if (idx >= _top && idx < _top + MaxRows && idx < _items.Count && _selected != idx)
            {
                _selected = idx;
                EnsureVisible(idx);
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
            int idx = _top + (e.Y - Pad) / _rowH;
            bool over = idx >= _top && idx < _top + MaxRows && idx < _items.Count;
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

            int rows = Math.Min(_items.Count - _top, MaxRows);
            bool scroll = _items.Count > MaxRows;
            int textRight = scroll ? Width - 16 : Width - Pad - 8;
            for (int i = 0; i < rows; i++)
            {
                int itemIdx = _top + i;
                var row = new Rectangle(Pad, Pad + i * _rowH, Width - Pad * 2 - 1, _rowH - 2);
                bool sel = itemIdx == _selected;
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
                TextRenderer.DrawText(g, _items[itemIdx].Label, Theme.UiFont,
                    new Rectangle(tx, row.Y, textRight - tx, row.Height),
                    sel ? Color.White : Theme.Text,
                    TextFormatFlags.VerticalCenter | TextFormatFlags.Left |
                    TextFormatFlags.EndEllipsis | TextFormatFlags.NoPrefix);
            }

            if (scroll)
            {
                int trackH = Height - Pad * 2;
                float frac = (float)MaxRows / _items.Count;
                int thumbH = Math.Max(18, (int)(trackH * frac));
                int thumbY = Pad + (int)((float)_top / MaxTop() * (trackH - thumbH));
                using var tb = new SolidBrush(Color.FromArgb(90, Theme.TextDim));
                using var tp = Theme.RoundedPath(new Rectangle(Width - 10, thumbY, 5, thumbH), 2);
                g.FillPath(tb, tp);
            }
        }
    }
}
