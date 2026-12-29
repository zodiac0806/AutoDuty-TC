using System;

namespace AutoDuty.Windows;

/// <summary>設定頁搜尋的比對規則。不碰 ImGui，<c>tests/ConfigSearch</c> 直接連結這個檔測。</summary>
internal static class SettingsSearchMatch
{
    /// <summary>以空白（含全形空白）切成詞；全空白回空陣列，代表沒在搜尋。</summary>
    public static string[] Terms(string? raw)
    {
        if (string.IsNullOrWhiteSpace(raw))
            return [];
        return raw.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
    }

    /// <summary>
    /// 每個詞都要出現在任一段文字裡（不分大小寫）；沒有詞＝全部符合。
    /// 詞可以分散在不同段：分節標題對到一個、列標籤對到另一個也算。
    /// </summary>
    public static bool Matches(string[] terms, string? a, string? b = null, string? c = null, string? d = null, string? e = null)
    {
        foreach (var term in terms)
        {
            if (!Has(a, term) && !Has(b, term) && !Has(c, term) && !Has(d, term) && !Has(e, term))
                return false;
        }
        return true;
    }

    private static bool Has(string? text, string term)
        => text != null && text.Contains(term, StringComparison.OrdinalIgnoreCase);
}
