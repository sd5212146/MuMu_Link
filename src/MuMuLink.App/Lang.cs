namespace MuMuLink.App;

/// <summary>
/// 极简双语支持：界面文字就地写两份，T(中文, English) 按当前语言取。
/// 语言存在 config.json 的 Language 字段（"zh" / "en"），在「关于 → 语言」切换。
/// 注意：不要在 Log 里用 T()，日志始终中文。
/// </summary>
internal static class Lang
{
    public static bool IsEn { get; private set; }

    public static void Set(string? lang) =>
        IsEn = string.Equals(lang, "en", StringComparison.OrdinalIgnoreCase);

    public static string T(string zh, string en) => IsEn ? en : zh;

    /// <summary>带 {0} 这类占位符的格式化文本；两个模板都必须用同样的占位符序号。</summary>
    public static string F(string zh, string en, params object[] args) =>
        string.Format(IsEn ? en : zh, args);
}
