using MuMuLink.Core.Utils;

namespace MuMuLink.App;

internal static class Program
{
    [STAThread]
    private static void Main(string[] args)
    {
        try { Logger.OpenFile(Path.Combine(AppPaths.DataDir, "logs", DateTime.Now.ToString("yyyyMMdd") + ".log")); } catch { }
        var lvl = Environment.GetEnvironmentVariable("MUMULINK_LOG");
        if (!string.IsNullOrEmpty(lvl) && Enum.TryParse(lvl, true, out Logger.Level lv)) Logger.MinLevel = lv;

        ApplicationConfiguration.Initialize();
        Application.SetHighDpiMode(HighDpiMode.PerMonitorV2);

        // 任何未捕获异常都要落盘，否则用户只能看到“闪退”
        Application.ThreadException += (_, e) => LogFatal(e.Exception);
        AppDomain.CurrentDomain.UnhandledException += (_, e) => LogFatal(e.ExceptionObject as Exception);

        // 让窗口拿到最高精度定时器（1ms），否则 Sleep/等待会按 15.6ms 对齐，影响音频与输入节奏。
        // 用 try 兜住：曾出现过 EntryPointNotFoundException（winmm 入口点解析失败）
        // 让程序在启动瞬间无窗口退出（2026-12-29 11:32 事件日志 .NET Runtime 1026）。
        try { Native.TimeBeginPeriod(1); } catch { }

        try { Application.Run(new MainForm(args)); }
        catch (Exception e) { LogFatal(e); throw; }

        try { Native.TimeEndPeriod(1); } catch { }
    }

    private static void LogFatal(Exception? e)
    {
        if (e == null) return;
        Logger.E("未处理异常: " + e); 
        Logger.Flush();
    }
}

internal static class Native
{
    [System.Runtime.InteropServices.DllImport("winmm.dll", EntryPoint = "timeBeginPeriod")]
    public static extern uint TimeBeginPeriod(uint period);

    [System.Runtime.InteropServices.DllImport("winmm.dll", EntryPoint = "timeEndPeriod")]
    public static extern uint TimeEndPeriod(uint period);
}
