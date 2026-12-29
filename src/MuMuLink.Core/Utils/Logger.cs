using System.Text;

namespace MuMuLink.Core.Utils;

/// <summary>
/// 轻量日志：同时写文件与内存环形缓冲（UI 里的"运行日志"面板读它）。
/// 投屏链路对延迟敏感，日志必须异步且不阻塞采集/渲染线程。
/// </summary>
public static class Logger
{
    public enum Level { Trace = 0, Debug = 1, Info = 2, Warn = 3, Error = 4 }

    private static readonly object Gate = new();
    private static StreamWriter? _writer;
    private static readonly Queue<string> Ring = new();
    private const int RingCapacity = 800;

    public static Level MinLevel { get; set; } = Level.Info;

    /// <summary>新日志到达时回调（订阅方需自行切回 UI 线程）。</summary>
    public static event Action<string>? LineLogged;

    public static void OpenFile(string path)
    {
        lock (Gate)
        {
            try
            {
                Directory.CreateDirectory(Path.GetDirectoryName(path)!);
                _writer?.Flush();
                _writer?.Dispose();
                _writer = new StreamWriter(path, append: true, Encoding.UTF8) { AutoFlush = true };
            }
            catch
            {
                _writer = null; // 日志文件写不进去不影响主流程
            }
        }
    }

    public static void Flush()
    {
        lock (Gate) { _writer?.Flush(); }
    }

    public static IReadOnlyList<string> Snapshot()
    {
        lock (Gate) { return Ring.ToArray(); }
    }

    public static void Log(Level level, string msg)
    {
        if (level < MinLevel) return;
        var line = $"{DateTime.Now:HH:mm:ss.fff} [{level.ToString()[0]}] {msg}";

        lock (Gate)
        {
            Ring.Enqueue(line);
            while (Ring.Count > RingCapacity) Ring.Dequeue();
            _writer?.WriteLine(line);
            if (level >= Level.Warn) _writer?.Flush();
        }

        try { LineLogged?.Invoke(line); } catch { /* 订阅方异常不影响日志 */ }
    }

    public static void T(string m) => Log(Level.Trace, m);
    public static void D(string m) => Log(Level.Debug, m);
    public static void I(string m) => Log(Level.Info, m);
    public static void W(string m) => Log(Level.Warn, m);
    public static void E(string m) => Log(Level.Error, m);
    public static void E(string m, Exception e) => Log(Level.Error, $"{m}: {e.GetType().Name}: {e.Message}");
}
