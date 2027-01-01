using System.ComponentModel;
using System.Diagnostics;
using System.Text;
using MuMuLink.Core.Switch;
using MuMuLink.Core.Utils;

namespace MuMuLink.Core.Cast;

/// <summary>
/// Windows 防火墙放行：投送转播靠局域网入站流量（TCP 27184 画面+声音、UDP 27185 自动发现）。
/// Windows 把 Wi-Fi 当「公共网络」时默认拦入站，表现就是「安卓电视/便携屏搜不到电脑，或者搜到点不进」。
/// 这里维护一条程序级入站规则「MuMuLink Cast Relay」（任意协议，只放行当前 MuMuLink.exe）：
/// 查询不需要管理员权限；写入需要管理员，用 UAC 提权跑一次 netsh（用户点一下「是」就行）。
/// 和 SwitchFirewall 是同一套思路，只是规则名和协议不同。
/// </summary>
public static class CastFirewall
{
    public const string RuleName = "MuMuLink Cast Relay";

    private static readonly Encoding Raw = Encoding.Latin1;

    /// <summary>检查规则是否存在；programMatches 表示规则放行的正是当前这份 MuMuLink.exe。</summary>
    public static FirewallState Check(out bool programMatches)
    {
        programMatches = false;
        try
        {
            string show = $"advfirewall firewall show rule name=\"{RuleName}\" verbose";
            if (!RunNetsh(show, out int code, out string output))
                return FirewallState.Unknown;
            if (code != 0) return code == 1 ? FirewallState.Missing : FirewallState.Failed;

            string exe = Environment.ProcessPath ?? "";
            programMatches = exe.Length > 0 && output.Contains(exe, StringComparison.OrdinalIgnoreCase);
            return FirewallState.Allowed;
        }
        catch (Exception e)
        {
            Logger.W("检查投送防火墙规则失败: " + e.Message);
            return FirewallState.Unknown;
        }
    }

    /// <summary>
    /// 写入放行规则（弹 UAC，删旧加新，避免同名规则指向旧路径/重复堆积）。
    /// 成功返回 true；用户点了「否」时 error="cancel"；其它失败用 error 说明原因。
    /// </summary>
    public static bool AddRule(out string error)
    {
        error = "";
        string exe = Environment.ProcessPath ?? "";
        if (exe.Length == 0) { error = "找不到当前程序路径"; return false; }

        string delete = $"netsh advfirewall firewall delete rule name=\"{RuleName}\" >nul 2>&1";
        string add = $"netsh advfirewall firewall add rule name=\"{RuleName}\" dir=in action=allow " +
                     $"program=\"{exe}\" protocol=any profile=any enable=yes";
        // cmd /s /c "..." 会剥掉最外层的引号，里面 netsh 的参数引号原样保留
        string args = $"/s /c \"{delete} & {add}\"";
        try
        {
            var psi = new ProcessStartInfo
            {
                FileName = "cmd.exe",
                Arguments = args,
                UseShellExecute = true,
                Verb = "runas",
                WindowStyle = ProcessWindowStyle.Hidden,
            };
            using var p = Process.Start(psi);
            if (p == null) { error = "无法启动管理员进程"; return false; }
            if (!p.WaitForExit(20000)) { error = "操作超时，请重试"; return false; }
            if (p.ExitCode != 0) { error = $"netsh 返回错误码 {p.ExitCode}"; return false; }
            if (Check(out _) != FirewallState.Allowed)
            {
                error = "规则没有写进去，可能被安全软件拦了";
                return false;
            }
            Logger.I("防火墙已放行投送端口(TCP 27184 / UDP 27185): " + exe);
            return true;
        }
        catch (Win32Exception ex) when (ex.NativeErrorCode == 1223)
        {
            error = "cancel";
            return false;
        }
        catch (Exception ex)
        {
            Logger.W("添加投送防火墙规则失败: " + ex.Message);
            error = ex.Message;
            return false;
        }
    }

    /// <summary>跑一条 netsh 命令并抓输出（按 Latin1 读，避免中文系统 GBK 输出解码出错）。</summary>
    private static bool RunNetsh(string arguments, out int exitCode, out string output)
    {
        exitCode = -1;
        output = "";
        var psi = new ProcessStartInfo
        {
            FileName = "netsh.exe",
            Arguments = arguments,
            UseShellExecute = false,
            CreateNoWindow = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            StandardOutputEncoding = Raw,
            StandardErrorEncoding = Raw,
        };
        using var p = Process.Start(psi);
        if (p == null) return false;
        string stdout = p.StandardOutput.ReadToEnd();
        string stderr = p.StandardError.ReadToEnd();
        if (!p.WaitForExit(8000))
        {
            try { p.Kill(); } catch { }
            return false;
        }
        exitCode = p.ExitCode;
        output = stdout + "\n" + stderr;
        return true;
    }
}
