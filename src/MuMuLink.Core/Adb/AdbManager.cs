using System.Diagnostics;
using System.Text;
using MuMuLink.Core.Utils;

namespace MuMuLink.Core.Adb;

public sealed record AdbDevice(string Serial, string State, string Model)
{
    public bool IsUsb => !Serial.Contains(':');
    public override string ToString() => $"{Model} ({Serial}, {State})";
}

public sealed record AdbResult(int ExitCode, string StdOut, string StdErr)
{
    public bool Ok => ExitCode == 0;
}

public sealed record AdbService(string Label, string Host, int Port)
{
    public string Address => Port > 0 ? $"{Host}:{Port}" : Host;
    public override string ToString() => $"{Label}  ({Address})";
}

/// <summary>
/// 设备上的一块屏幕（来自 dumpsys display 的 mBaseDisplayInfo）。折叠屏/翻盖机有内外两块内建屏，
/// 合盖时内屏 state=OFF、外屏 state=ON；也带 scrcpy 自己建的 VIRTUAL 屏（必须排除）。
/// </summary>
public sealed record DeviceDisplay(int Id, string Name, int Width, int Height, bool IsOn, bool IsInternal, bool IsVirtual)
{
    public bool Usable => IsInternal && !IsVirtual;
    public override string ToString() => $"#{Id} {Name} {Width}x{Height} {(IsOn ? "ON" : "OFF")} {(IsVirtual ? "VIRTUAL" : "")}".Trim();
}

/// <summary>
/// adb 客户端封装。所有连接都走我们自带的 adb.exe，避免和系统里其它版本的 adb 抢同一个 server。
/// </summary>
public sealed class AdbManager
{
    public string AdbPath { get; }

    public AdbManager(string? adbPath = null)
    {
        AdbPath = adbPath ?? AppPaths.ResolveAdb()
            ?? throw new FileNotFoundException("找不到 adb.exe，请在设置里指定 platform-tools 路径");
    }

    private static readonly object PathGate = new();

    public AdbResult Run(string arguments, int timeoutMs = 20000)
    {
        var psi = new ProcessStartInfo
        {
            FileName = AdbPath,
            Arguments = arguments,
            UseShellExecute = false,
            CreateNoWindow = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            StandardOutputEncoding = Encoding.UTF8,
            StandardErrorEncoding = Encoding.UTF8,
        };

        using var p = Process.Start(psi) ?? throw new InvalidOperationException("adb 启动失败");
        var so = p.StandardOutput.ReadToEnd();
        var se = p.StandardError.ReadToEnd();
        if (!p.WaitForExit(timeoutMs))
        {
            try { p.Kill(true); } catch { }
            return new AdbResult(-1, so, se + "\n[timeout]");
        }
        return new AdbResult(p.ExitCode, so, se);
    }

    /// <summary>确保 adb server 在跑（首次调用会拉起 daemon，可能耗时数秒）。</summary>
    public void EnsureServer()
    {
        var r = Run("start-server", 30000);
        if (!r.Ok) Logger.W("adb start-server 返回异常: " + r.StdErr.Trim());
    }

    /// <summary>
    /// 程序退出时收掉自己拉起的 adb server：adb daemon 是脱离父进程常驻的，不管就会一直锁着
    /// runtime\adb.exe，导致发布包文件夹删不掉/改不了名。只碰从本路径启动的 adb 进程，
    /// 用户自己装的 platform-tools 不动。
    /// </summary>
    public void ShutdownOwnServer()
    {
        try
        {
            if (!HasOwnAdbProcess()) return;
            Run("kill-server", 5000);
            // kill-server 偶发残留（daemon 正忙）：再按路径强杀一次兜底
            foreach (var pr in Process.GetProcessesByName("adb"))
            {
                try
                {
                    if (string.Equals(pr.MainModule?.FileName, AdbPath, StringComparison.OrdinalIgnoreCase))
                    {
                        pr.Kill(true);
                        pr.WaitForExit(2000);
                    }
                }
                catch { /* 权限不够就跳过 */ }
                finally { pr.Dispose(); }
            }
        }
        catch (Exception e) { Logger.D("adb 收尾失败: " + e.Message); }
    }

    private bool HasOwnAdbProcess()
    {
        foreach (var pr in Process.GetProcessesByName("adb"))
        {
            try
            {
                if (string.Equals(pr.MainModule?.FileName, AdbPath, StringComparison.OrdinalIgnoreCase))
                    return true;
            }
            catch { /* 个别进程读不到 MainModule */ }
            finally { pr.Dispose(); }
        }
        return false;
    }

    public List<AdbDevice> ListDevices()
    {
        var list = new List<AdbDevice>();
        var r = Run("devices -l", 10000);
        if (!r.Ok) return list;

        foreach (var raw in r.StdOut.Split('\n'))
        {
            var line = raw.Trim();
            if (line.Length == 0 || line.StartsWith("List of devices")) continue;
            if (line.Contains("daemon")) continue;

            var parts = line.Split(' ', StringSplitOptions.RemoveEmptyEntries);
            if (parts.Length < 2) continue;
            string state = parts[1];
            string model = parts.FirstOrDefault(x => x.StartsWith("model:"))?.Substring(6) ?? parts[0];
            list.Add(new AdbDevice(parts[0], state, model));
        }
        return list;
    }

    /// <summary>网络模式：adb connect ip[:port]。</summary>
    public bool Connect(string hostPort)
    {
        var r = Run($"connect {hostPort}", 15000);
        // 必须真的看到 “connected to / already connected to”。
        // 以前只排除了 unable/failed，漏了 “cannot connect to”（超时/拒连）——它退出码常常是 0，
        // 会被当成成功，后面接着用数据线设备连上却提示“已用无线连接，可以拔线了”，一拔就掉。
        string text = (r.StdOut + " " + r.StdErr).Trim();
        bool ok = r.Ok && text.Contains("connected to", StringComparison.OrdinalIgnoreCase)
                          && !text.Contains("cannot", StringComparison.OrdinalIgnoreCase)
                          && !text.Contains("unable", StringComparison.OrdinalIgnoreCase)
                          && !text.Contains("failed", StringComparison.OrdinalIgnoreCase);
        if (!ok) Logger.W("adb connect 失败: " + text);
        return ok;
    }

    private static string SerialArg(string? serial) =>
        string.IsNullOrEmpty(serial) ? "" : $"-s {Quote(serial)} ";

    /// <summary>
    /// 把掌机的 adb 改成同时监听 TCP 端口（经典无线模式）。<b>需要此刻正用数据线连着</b>，
    /// 掌机重启后失效，要再插一次线重开。完全可逆：<see cref="BackToUsb"/>。
    /// </summary>
    public AdbResult TcpMode(string? serial, int port)
    {
        var r = Run($"{SerialArg(serial)}tcpip {port}", 20000);
        bool ok = r.Ok && !r.StdOut.Contains("error", StringComparison.OrdinalIgnoreCase)
                            && !r.StdErr.Contains("error", StringComparison.OrdinalIgnoreCase);
        Logger.I($"adb tcpip {port} -> {(ok ? "ok" : "失败")} {(r.StdOut + r.StdErr).Trim()}");
        return r with { ExitCode = ok ? 0 : (r.Ok ? 1 : r.ExitCode) };
    }

    /// <summary>把掌机切回“只用数据线”，之前开的 TCP 监听会关掉。</summary>
    public AdbResult BackToUsb(string? serial)
    {
        var r = Run($"{SerialArg(serial)}usb", 20000);
        Logger.I("adb usb -> " + (r.StdOut + r.StdErr).Trim());
        return r;
    }

    /// <summary>
    /// 读掌机在 WiFi 上的 IPv4。不同机型网卡名不一样（wlan0 / ath0 / swlan0…），
    /// 所以先试 wlan0，不行再扫全部接口，排除回环和 usb 相关接口。
    /// </summary>
    public string? WifiIp(string? serial)
    {
        var r = Shell(serial, "ip -f inet addr show wlan0", 8000);
        var m = System.Text.RegularExpressions.Regex.Match(r.StdOut, @"inet\s+(\d+\.\d+\.\d+\.\d+)");
        if (m.Success) return m.Groups[1].Value;

        // 网卡不叫 wlan0：把全部接口列出来，按接口名逐段判断
        var all = Shell(serial, "ip -f inet addr", 8000);
        string iface = "";
        foreach (var raw in all.StdOut.Split('\n'))
        {
            var line = raw.Trim();
            var head = System.Text.RegularExpressions.Regex.Match(line, @"^\d+:\s+(\S+?)(:|@)");
            if (head.Success) { iface = head.Groups[1].Value; continue; }

            var ip = System.Text.RegularExpressions.Regex.Match(line, @"inet\s+(\d+\.\d+\.\d+\.\d+)");
            if (!ip.Success) continue;
            if (iface.StartsWith("lo") || iface.Contains("rndis") || iface.Contains("usb") ||
                iface.Contains("tether") || ip.Groups[1].Value == "127.0.0.1") continue;

            Logger.I("无线地址（网卡 " + iface + "）= " + ip.Groups[1].Value);
            return ip.Groups[1].Value;
        }
        return null;
    }

    /// <summary>
    /// 列出局域网里正在广播的 adb 设备（免输 IP）。注意：mDNS 只能“发现”，
    /// 掌机必须已经处于无线模式（adb tcpip 或开了无线调试）才会出现在这里。
    /// </summary>
    public List<AdbService> MdnsServices()
    {
        var list = new List<AdbService>();
        var r = Run("mdns services", 15000);
        if (!r.Ok) { Logger.W("adb mdns services 失败: " + (r.StdOut + r.StdErr).Trim()); return list; }

        foreach (var raw in r.StdOut.Split('\n'))
        {
            var line = raw.Trim();
            if (line.Length == 0 || line.StartsWith("List of")) continue;
            if (!line.Contains("adb", StringComparison.OrdinalIgnoreCase)) continue;

            // 真实输出列之间是空白，端口可能写成 "port: 5555" 也可能就是一个数字
            int port = 0;
            var pm = System.Text.RegularExpressions.Regex.Match(line, @"port[:=]?\s*(\d{2,5})");
            if (pm.Success) port = int.Parse(pm.Groups[1].Value);

            // 地址优先拿真 IPv4；拿不到就从 adb-192-168-1-23.local 这种名字里拆
            string host = "";
            var ip = System.Text.RegularExpressions.Regex.Match(line, @"(?<!\d)(\d{1,3}\.\d{1,3}\.\d{1,3}\.\d{1,3})(?!\d)");
            if (ip.Success) host = ip.Groups[1].Value;
            else
            {
                var dash = System.Text.RegularExpressions.Regex.Match(line, @"(\d+)-(\d+)-(\d+)-(\d+)");
                if (dash.Success)
                    host = $"{dash.Groups[1].Value}.{dash.Groups[2].Value}.{dash.Groups[3].Value}.{dash.Groups[4].Value}";
            }
            if (host.Length == 0) continue;      // 只有 .local 域名时 adb connect 不一定能解，不拿来误人
            if (port == 0)
            {
                var cols = line.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries);
                var last = cols.LastOrDefault() ?? "";
                if (int.TryParse(last, out int pp) && pp > 0) port = pp;
            }
            if (port == 0) port = 5555;          // 老式 tcpip 广播有时不带端口列

            var first = line.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries).FirstOrDefault() ?? "adb";
            bool tls = line.Contains("tls", StringComparison.OrdinalIgnoreCase);
            list.Add(new AdbService(tls ? first + "（无线调试）" : first, host, port));
        }
        Logger.I($"mdns 发现 {list.Count} 个候选：" + string.Join(", ", list.ConvertAll(s => s.Address)));
        return list;
    }

    public void Forward(string serial, int localPort, string remoteName)
    {
        var r = Run($"-s {Quote(serial)} forward tcp:{localPort} {Quote(remoteName)}", 10000);
        if (!r.Ok) throw new InvalidOperationException("adb forward 失败: " + (r.StdOut + r.StdErr).Trim());
    }

    public void RemoveForward(string serial, int localPort)
    {
        Run($"-s {Quote(serial)} forward --remove tcp:{localPort}", 5000);
    }

    public void Push(string serial, string local, string remote, int timeoutMs = 60000)
    {
        var r = Run($"-s {Quote(serial)} push {Quote(local)} {Quote(remote)}", timeoutMs);
        if (!r.Ok) throw new InvalidOperationException("adb push 失败: " + (r.StdOut + r.StdErr).Trim());
    }

    public AdbResult Shell(string serial, string command, int timeoutMs = 15000)
        => Run($"-s {Quote(serial)} shell {command}", timeoutMs);

    /// <summary>
    /// 列出设备上的屏幕（displayId、尺寸、是否亮着）。只取 dumpsys display 里每块屏的 mBaseDisplayInfo 那一行，
    /// 数据量很小（3~5 行），可安全地用于 1~2 秒一次的翻盖/亮屏轮询。
    /// 解析失败返回空表，调用方兜底 display 0。
    /// </summary>
    public List<DeviceDisplay> ListDisplays(string? serial)
    {
        var list = new List<DeviceDisplay>();
        var r = Shell(serial, "dumpsys display | grep mBaseDisplayInfo", 4000);
        if (!r.Ok) return list;

        foreach (var raw in r.StdOut.Split('\n'))
        {
            var line = raw.Trim();
            if (!line.StartsWith("mBaseDisplayInfo=DisplayInfo{")) continue;
            var mId = System.Text.RegularExpressions.Regex.Match(line, @"displayId (\d+)");
            var mSize = System.Text.RegularExpressions.Regex.Match(line, @"real (\d+) x (\d+)");
            var mState = System.Text.RegularExpressions.Regex.Match(line, @"\bstate (ON|OFF|UNKNOWN|DOZE|DOZE_SUSPEND)");
            var mType = System.Text.RegularExpressions.Regex.Match(line, @"\btype ([A-Z_]+)");
            var mName = System.Text.RegularExpressions.Regex.Match(line, "^mBaseDisplayInfo=DisplayInfo\\{\"([^\"]*)\"");
            if (!mId.Success || !mSize.Success) continue;

            string type = mType.Success ? mType.Groups[1].Value : "";
            bool isVirtual = type == "VIRTUAL";
            bool isInternal = type == "INTERNAL";
            bool isOn = mState.Success && (mState.Groups[1].Value == "ON" || mState.Groups[1].Value == "DOZE");
            int id = int.Parse(mId.Groups[1].Value);
            if (list.Any(d => d.Id == id)) continue;
            list.Add(new DeviceDisplay(id, mName.Success ? mName.Groups[1].Value : $"display {id}",
                int.Parse(mSize.Groups[1].Value), int.Parse(mSize.Groups[2].Value), isOn, isInternal, isVirtual));
        }
        list.Sort((a, b) => a.Id.CompareTo(b.Id));
        return list;
    }

    /// <summary>
    /// 当前应该投的屏幕 id：优先“亮着的内建屏”，多块亮着时取 id 最小的（展开态内屏 0 优先）；
    /// 解析不到就返回 0（默认屏）。
    /// </summary>
    public int ActiveDisplayId(string? serial)
    {
        var list = ListDisplays(serial);
        var usable = list.Where(d => d.Usable).ToList();
        var on = usable.Where(d => d.IsOn).OrderBy(d => d.Id).FirstOrDefault();
        if (on != null) return on.Id;
        return usable.OrderBy(d => d.Id).FirstOrDefault()?.Id ?? 0;
    }

    /// <summary>设备是否有多块内建屏（折叠屏/翻盖机）——只有这类设备才值得开亮屏轮询。</summary>
    public bool HasMultipleInternalDisplays(string? serial) => ListDisplays(serial).Count(d => d.Usable) > 1;

    /// <summary>
    /// 查询物理屏幕当前是否真的亮着。注意：scrcpy 用 setDisplayPowerMode 熄屏后，
    /// dumpsys display 的 state 仍是 ON（实测 Android 13 / AYANEO Pocket MICRO 2），
    /// 真正的面板电源状态在 dumpsys SurfaceFlinger 的 Displays 列表里（每块屏一段，带 powerMode=）。
    /// 必须排除 scrcpy 自己建的 virtual 屏（它永远是 powerMode=On，曾导致误判为已亮屏）。
    /// 用户手动按电源键点亮屏幕时 internal 屏的 powerMode 会变回 On；拿不到状态返回 null。
    /// displayIndex 是内建屏序号（单屏为 0；多内建屏时按列表顺序取，越界取第一块）。
    /// </summary>
    public bool? ScreenPowerOn(string? serial, int displayIndex = 0)
    {
        var r = Shell(serial, "dumpsys SurfaceFlinger 2>/dev/null | grep -E '^Display [0-9]+ \\((internal|virtual|external)|powerMode='", 4000);
        var text = r.StdOut;
        if (string.IsNullOrWhiteSpace(text))
        {
            // 个别老系统没有 grep -E 或 SurfaceFlinger 输出格式不同，退回整份 dump
            var full = Shell(serial, "dumpsys SurfaceFlinger", 5000);
            text = full.StdOut;
        }
        if (string.IsNullOrWhiteSpace(text)) return null;

        var internalModes = new List<string>();
        var otherModes = new List<string>();
        string? kind = null;
        foreach (var raw in text.Split('\n'))
        {
            var line = raw.Trim();
            if (line.StartsWith("Display ", StringComparison.Ordinal))
            {
                var m = System.Text.RegularExpressions.Regex.Match(line, @"^Display \d+ \(([a-z]+)");
                kind = m.Success ? m.Groups[1].Value : null;
                continue;
            }
            if (!line.StartsWith("powerMode=", StringComparison.Ordinal)) continue;
            var mode = line.Substring("powerMode=".Length).Trim();
            if (mode.Length == 0) continue;
            if (kind == "internal") internalModes.Add(mode);
            else if (kind != "virtual" && kind != "external") otherModes.Add(mode);
            kind = null;
        }
        string? result = internalModes.Count > 0
            ? (displayIndex >= 0 && displayIndex < internalModes.Count ? internalModes[displayIndex] : internalModes[0])
            : otherModes.FirstOrDefault();
        if (string.IsNullOrEmpty(result)) return null;
        return result.Equals("On", StringComparison.OrdinalIgnoreCase)
            || result.Equals("Doze", StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>
    /// 启动设备端服务进程（阻塞式 adb shell，进程活着代表服务活着）。
    /// 调用方负责读取 stderr 日志并在结束时 Kill。
    /// </summary>
    public Process StartService(string serial, string shellCommand)
    {
        var psi = new ProcessStartInfo
        {
            FileName = AdbPath,
            Arguments = $"-s {Quote(serial)} shell {shellCommand}",
            UseShellExecute = false,
            CreateNoWindow = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            StandardOutputEncoding = Encoding.UTF8,
            StandardErrorEncoding = Encoding.UTF8,
        };
        return Process.Start(psi) ?? throw new InvalidOperationException("无法启动 adb shell");
    }

    private static string Quote(string s) => "\"" + s.Replace("\"", "\\\"") + "\"";
}
