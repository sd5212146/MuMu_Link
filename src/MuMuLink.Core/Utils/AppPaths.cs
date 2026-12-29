namespace MuMuLink.Core.Utils;

/// <summary>
/// 运行时依赖的定位：优先使用随程序分发的 runtime 目录，其次回落到开发环境的 DEV\ins。
/// 这样"发布包自包含"和"开发时直接跑"两种场景都不用改配置。
/// </summary>
public static class AppPaths
{
    public static string AppDir { get; } = AppContext.BaseDirectory;

    public static string DataDir { get; } = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "MuMuLink");

    static AppPaths()
    {
        try { Directory.CreateDirectory(DataDir); } catch { /* 只读场景下忽略 */ }
    }

    /// <summary>从给定目录逐级向上查找满足条件的文件，返回命中的绝对路径。</summary>
    private static string? WalkUp(string start, Func<string, string?> probe, int maxUp = 8)
    {
        var dir = new DirectoryInfo(start);
        for (int i = 0; i < maxUp && dir != null; i++, dir = dir.Parent)
        {
            var hit = probe(dir.FullName);
            if (hit != null) return hit;
        }
        return null;
    }

    public static string? FindFirst(params string[] candidates)
    {
        foreach (var c in candidates)
        {
            if (Path.IsPathRooted(c))
            {
                if (File.Exists(c)) return c;
            }
            else
            {
                var local = Path.Combine(AppDir, c);
                if (File.Exists(local)) return local;
                var hit = WalkUp(AppDir, d =>
                {
                    var p = Path.Combine(d, c);
                    return File.Exists(p) ? p : null;
                });
                if (hit != null) return hit;
            }
        }
        return null;
    }

    /// <summary>adb.exe：环境变量 > 程序目录 runtime > 开发环境 DEV\ins\platform-tools > PATH。</summary>
    public static string? ResolveAdb()
    {
        var env = Environment.GetEnvironmentVariable("MUMULINK_ADB");
        if (!string.IsNullOrWhiteSpace(env) && File.Exists(env)) return env;

        return FindFirst(
            Path.Combine("runtime", "adb.exe"),
            Path.Combine("DEV", "ins", "platform-tools", "adb.exe"),
            Path.Combine("DEV", "ins", "scrcpy-v5.2", "scrcpy-win64-v5.2", "adb.exe"));
    }

    /// <summary>scrcpy-server.jar（发布包里叫 runtime\scrcpy-server）。</summary>
    public static string? ResolveServerJar() => FindFirst(
        Path.Combine("runtime", "scrcpy-server"),
        Path.Combine("runtime", "scrcpy-server.jar"),
        Path.Combine("DEV", "ins", "scrcpy-v5.2", "scrcpy-win64-v5.2", "scrcpy-server"));

    /// <summary>avcodec-63.dll 所在目录（进程内解码用）：环境变量 > 程序目录 runtime > 开发环境 scrcpy 目录。</summary>
    public static string? ResolveAvCodecDir()
    {
        var env = Environment.GetEnvironmentVariable("MUMULINK_AVCODEC_DIR");
        if (!string.IsNullOrWhiteSpace(env) && File.Exists(Path.Combine(env, "avcodec-63.dll"))) return env;

        var dll = FindFirst(
            Path.Combine("runtime", "avcodec-63.dll"),
            Path.Combine("DEV", "ins", "scrcpy-v5.2", "scrcpy-win64-v5.2", "avcodec-63.dll"));
        return dll != null ? Path.GetDirectoryName(dll) : null;
    }

    /// <summary>ffmpeg.exe（软件解码后端 / 诊断工具用）。</summary>
    public static string? ResolveFfmpeg()
    {
        var env = Environment.GetEnvironmentVariable("MUMULINK_FFMPEG");
        if (!string.IsNullOrWhiteSpace(env) && File.Exists(env)) return env;

        var found = FindFirst(Path.Combine("runtime", "ffmpeg.exe"));
        if (found != null) return found;

        // 回落：PATH 里的 ffmpeg
        var fromPath = Environment.GetEnvironmentVariable("PATH")?
            .Split(';', StringSplitOptions.RemoveEmptyEntries)
            .Select(p => Path.Combine(p.Trim(), "ffmpeg.exe"))
            .FirstOrDefault(File.Exists);
        return fromPath;
    }
}
