using System.Globalization;
using System.Text;

namespace GbaMultiMenuBuilder.Services;

/// <summary>
/// 合卡游戏名称排序比较器：按「标点符号 → 数字自然序（1, 2, 10）→ 英文 A-Z（忽略大小写与全半角）→ 中文汉语拼音首字母 A-Z」确定性排序。
/// </summary>
public sealed class GameTitleNaturalComparer : IComparer<string?>
{
    private enum TokenKind
    {
        Punctuation = 0,
        Number = 1,
        Latin = 2,
        CjkOrOther = 3,
    }

    private const CompareOptions TextOptions = CompareOptions.IgnoreCase | CompareOptions.IgnoreWidth;
    private static readonly CompareInfo InvariantCompareInfo = CultureInfo.InvariantCulture.CompareInfo;
    private static readonly CompareInfo? PinyinCompareInfo = ResolvePinyinCompareInfo();
    private static readonly Encoding? Gb2312Encoding = ResolveGb2312Encoding();

    public static GameTitleNaturalComparer Ascending { get; } = new(descending: false);
    public static GameTitleNaturalComparer Descending { get; } = new(descending: true);

    private readonly bool _descending;

    private GameTitleNaturalComparer(bool descending)
    {
        _descending = descending;
    }

    int IComparer<string?>.Compare(string? x, string? y) => Compare(x, y, _descending);

    public static int Compare(string? x, string? y) => Compare(x, y, descending: false);

    public static int Compare(string? x, string? y, bool descending)
    {
        int cmp = CompareCore(x, y);
        return descending ? -cmp : cmp;
    }

    private static int CompareCore(string? x, string? y)
    {
        if (ReferenceEquals(x, y)) return 0;
        if (x is null) return -1;
        if (y is null) return 1;

        ReadOnlySpan<char> sx = x.AsSpan().Trim();
        ReadOnlySpan<char> sy = y.AsSpan().Trim();
        if (sx.IsEmpty || sy.IsEmpty)
        {
            if (sx.IsEmpty && sy.IsEmpty) return 0;
            return sx.IsEmpty ? -1 : 1;
        }

        int ix = 0, iy = 0;
        while (ix < sx.Length && iy < sy.Length)
        {
            TokenKind kx = Classify(sx[ix]);
            TokenKind ky = Classify(sy[iy]);
            if (kx != ky)
            {
                return ((int)kx).CompareTo((int)ky);
            }

            int startX = ix, startY = iy;
            while (ix < sx.Length && Classify(sx[ix]) == kx) ix++;
            while (iy < sy.Length && Classify(sy[iy]) == ky) iy++;

            ReadOnlySpan<char> segX = sx[startX..ix];
            ReadOnlySpan<char> segY = sy[startY..iy];
            int cmp = kx switch
            {
                TokenKind.Punctuation => ComparePunctuationSegment(segX, segY),
                TokenKind.Number => CompareNumberSegment(segX, segY),
                TokenKind.Latin => InvariantCompareInfo.Compare(segX, segY, TextOptions),
                _ => CompareCjkSegment(segX, segY),
            };
            if (cmp != 0) return cmp;
        }

        int remCmp = (sx.Length - ix).CompareTo(sy.Length - iy);
        if (remCmp != 0) return remCmp;

        return sx.Equals(sy, StringComparison.Ordinal)
            ? 0
            : sx.CompareTo(sy, StringComparison.Ordinal);
    }

    private static TokenKind Classify(char c)
    {
        char half = NormalizeHalfWidthChar(c);
        if (half is >= '0' and <= '9')
            return TokenKind.Number;
        if ((half is >= 'A' and <= 'Z') || (half is >= 'a' and <= 'z') ||
            (c is >= '\u00C0' and < '\u0250' && char.IsLetter(c)))
            return TokenKind.Latin;
        if (half < 0x80 || char.IsWhiteSpace(c) || char.IsPunctuation(c) || char.IsSymbol(c))
            return TokenKind.Punctuation;
        return TokenKind.CjkOrOther;
    }

    private static int ComparePunctuationSegment(ReadOnlySpan<char> a, ReadOnlySpan<char> b)
    {
        int min = Math.Min(a.Length, b.Length);
        for (int i = 0; i < min; i++)
        {
            int cmp = NormalizeHalfWidthChar(a[i]).CompareTo(NormalizeHalfWidthChar(b[i]));
            if (cmp != 0) return cmp;
        }
        return a.Length.CompareTo(b.Length);
    }

    private static int CompareNumberSegment(ReadOnlySpan<char> a, ReadOnlySpan<char> b)
    {
        int za = 0, zb = 0;
        while (za < a.Length && NormalizeHalfWidthChar(a[za]) == '0') za++;
        while (zb < b.Length && NormalizeHalfWidthChar(b[zb]) == '0') zb++;

        int sigLenA = a.Length - za;
        int sigLenB = b.Length - zb;
        if (sigLenA != sigLenB) return sigLenA.CompareTo(sigLenB);

        for (int k = 0; k < sigLenA; k++)
        {
            int cmp = NormalizeHalfWidthChar(a[za + k]).CompareTo(NormalizeHalfWidthChar(b[zb + k]));
            if (cmp != 0) return cmp;
        }

        // 数值相等（如 "1" 与 "01"）时按原始数字长度稳定排序
        return a.Length.CompareTo(b.Length);
    }

    private static int CompareCjkSegment(ReadOnlySpan<char> a, ReadOnlySpan<char> b)
    {
        if (PinyinCompareInfo is not null)
        {
            return PinyinCompareInfo.Compare(a, b, TextOptions);
        }

        return CompareTextFallbackGb2312(a, b);
    }

    private static int CompareTextFallbackGb2312(ReadOnlySpan<char> a, ReadOnlySpan<char> b)
    {
        string normA = NormalizeHalfWidthUpper(a);
        string normB = NormalizeHalfWidthUpper(b);
        if (Gb2312Encoding is not null)
        {
            byte[] bytesA = Gb2312Encoding.GetBytes(normA);
            byte[] bytesB = Gb2312Encoding.GetBytes(normB);
            int min = Math.Min(bytesA.Length, bytesB.Length);
            for (int i = 0; i < min; i++)
            {
                int cmp = bytesA[i].CompareTo(bytesB[i]);
                if (cmp != 0) return cmp;
            }
            int lenCmp = bytesA.Length.CompareTo(bytesB.Length);
            if (lenCmp != 0) return lenCmp;
        }

        return StringComparer.OrdinalIgnoreCase.Compare(normA, normB);
    }

    private static char NormalizeHalfWidthChar(char c)
    {
        if (c is >= '\uFF01' and <= '\uFF5E')
            return (char)(c - '\uFF01' + 0x21);
        if (c == '\u3000')
            return ' ';
        return c;
    }

    private static string NormalizeHalfWidthUpper(ReadOnlySpan<char> input)
    {
        Span<char> buf = input.Length <= 256 ? stackalloc char[input.Length] : new char[input.Length];
        for (int i = 0; i < input.Length; i++)
        {
            char c = NormalizeHalfWidthChar(input[i]);
            if (c is >= 'a' and <= 'z')
                c = (char)(c - 'a' + 'A');
            buf[i] = c;
        }
        return new string(buf);
    }

    private static CompareInfo? ResolvePinyinCompareInfo()
    {
        foreach (string cultureName in new[] { "zh-CN", "zh-Hans-CN", "zh-Hans" })
        {
            try
            {
                var ci = CultureInfo.GetCultureInfo(cultureName).CompareInfo;
                // Unicode 码点序为 口(U+53E3) < 塞(U+585E) < 恶(U+6076) < 黄(U+9EC4)
                // 汉语拼音序为 恶(E) < 黄(H) < 口(K) < 塞(S)
                if (ci.Compare("恶", "黄", TextOptions) < 0 &&
                    ci.Compare("黄", "口", TextOptions) < 0 &&
                    ci.Compare("口", "塞", TextOptions) < 0)
                {
                    return ci;
                }
            }
            catch (CultureNotFoundException)
            {
            }
        }
        return null;
    }

    private static Encoding? ResolveGb2312Encoding()
    {
        try
        {
            Encoding.RegisterProvider(CodePagesEncodingProvider.Instance);
            return Encoding.GetEncoding(936);
        }
        catch
        {
            return null;
        }
    }
}
