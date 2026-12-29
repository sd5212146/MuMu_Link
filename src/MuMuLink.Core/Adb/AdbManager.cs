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
