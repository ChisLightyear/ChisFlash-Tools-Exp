namespace ChisFlashWaterClient;

/// <summary>
/// 共享滚动日志缓冲积木（零 UI 依赖）：支持正序/倒序插入、按 key 原位更新进度行及行数上限裁剪。
/// </summary>
internal sealed class RollingLogBuffer
{
    private readonly List<string> lines = [];
    private readonly int maxLines;
    private readonly bool newestFirst;
    private string? activeReplaceKey;

    internal RollingLogBuffer(int maxLines, bool newestFirst)
    {
        if (maxLines <= 0) throw new ArgumentOutOfRangeException(nameof(maxLines));
        this.maxLines = maxLines;
        this.newestFirst = newestFirst;
    }

    internal int Count => lines.Count;

    internal void Append(string message)
    {
        activeReplaceKey = null;
        InsertLine(message);
    }

    internal void AppendOrReplace(string key, string message)
    {
        if (string.IsNullOrWhiteSpace(key))
        {
            Append(message);
            return;
        }

        if (lines.Count > 0 && string.Equals(activeReplaceKey, key, StringComparison.Ordinal))
        {
            int idx = newestFirst ? 0 : lines.Count - 1;
            lines[idx] = message;
            return;
        }

        InsertLine(message);
        activeReplaceKey = key;
    }

    internal void Clear()
    {
        lines.Clear();
        activeReplaceKey = null;
    }

    internal string BuildText() => string.Join(Environment.NewLine, lines);

    private void InsertLine(string message)
    {
        if (newestFirst)
        {
            lines.Insert(0, message);
            while (lines.Count > maxLines)
                lines.RemoveAt(lines.Count - 1);
        }
        else
        {
            lines.Add(message);
            if (lines.Count > maxLines)
                lines.RemoveRange(0, lines.Count - maxLines);
        }
    }
}
