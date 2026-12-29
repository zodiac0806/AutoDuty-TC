using System;
using System.Collections.Generic;
using System.Text;

namespace AutoDuty.Windows;

/// <summary>設定頁有標題可收合的區段；數值當陣列索引用。</summary>
internal enum ConfigSearchSection
{
    Overlay,
    Multibox,
    Dev,
    DutyConfig,
    Wrath,
    Bmai,
    W2W,
    Advanced,
    PreLoop,
    BetweenLoop,
    Termination,
}

/// <param name="TitleArg">標題 <c>.Loc(參數)</c> 的參數；沒有就是 null。</param>
/// <param name="Items">每列＝一個選項：標籤在前、說明在後，都是 <c>.Loc()</c> 前的原文。</param>
internal sealed record ConfigSearchSectionSource(
    ConfigSearchSection Id, ConfigSearchSection? Parent, string Title, string? TitleArg, string[][] Items);

/// <summary>區段層級的搜尋：只算每個區段有幾個選項符合，不碰 ImGui、不讀寫設定。</summary>
/// <remarks>
/// 一個選項的比對文字＝標籤＋說明＋所屬區段與上層區段的標題，原文與譯文都算；
/// 每個詞都要出現在同一個選項的比對文字裡才算這個選項符合。上層區段的符合數含子區段的。
/// </remarks>
internal sealed class ConfigSearchIndex
{
    public const int SectionCount = (int)ConfigSearchSection.Termination + 1;

    private readonly string[]?[] haystacks = new string[]?[SectionCount];
    private readonly int[] parents = new int[SectionCount];
    private readonly string[] titles = new string[SectionCount];

    private ConfigSearchIndex()
    {
        Array.Fill(parents, -1);
        Array.Fill(titles, string.Empty);
    }

    /// <summary>畫面上顯示的區段標題（已套譯文與參數）。</summary>
    public string Title(ConfigSearchSection section) => titles[(int)section];

    /// <param name="loc">原文→畫面上的字；查不到就回原文（同 ECommons <c>.Loc()</c>）。</param>
    public static ConfigSearchIndex Build(IReadOnlyList<ConfigSearchSectionSource> sources, Func<string, string> loc)
    {
        var index = new ConfigSearchIndex();
        var titleText = new string[SectionCount];
        foreach (var s in sources)
        {
            var id = (int)s.Id;
            index.titles[id] = FillArg(loc(s.Title), s.TitleArg);
            titleText[id] = FillArg(s.Title, s.TitleArg) + "\n" + index.titles[id];
            index.parents[id] = s.Parent is { } p ? (int)p : -1;
        }

        foreach (var s in sources)
        {
            var context = titleText[(int)s.Id];
            if (s.Parent is { } p)
                context += "\n" + titleText[(int)p];

            var items = new string[s.Items.Length];
            for (var i = 0; i < items.Length; i++)
            {
                var sb = new StringBuilder(context);
                foreach (var part in s.Items[i])
                {
                    var text = StripImGuiId(part);
                    sb.Append('\n').Append(text).Append('\n').Append(loc(text));
                }
                items[i] = sb.ToString();
            }
            index.haystacks[(int)s.Id] = items;
        }
        return index;
    }

    /// <summary>
    /// 把每個區段符合的選項數寫進 <paramref name="hits"/>（長度 <see cref="SectionCount"/>），回傳符合的選項總數。
    /// 沒有詞時全部是 0。
    /// </summary>
    public int Count(string[] terms, int[] hits)
    {
        Array.Clear(hits);
        if (terms.Length == 0)
            return 0;

        var total = 0;
        for (var s = 0; s < SectionCount; s++)
        {
            var items = haystacks[s];
            if (items == null)
                continue;

            var n = 0;
            foreach (var h in items)
            {
                if (SettingsSearchMatch.Matches(terms, h))
                    n++;
            }

            hits[s] += n;
            if (parents[s] >= 0)
                hits[parents[s]] += n;
            total += n;
        }
        return total;
    }

    /// <summary>ImGui 標籤 <c>##</c> 之後是 ID、不顯示，不拿來比對。</summary>
    internal static string StripImGuiId(string label)
    {
        var cut = label.IndexOf("##", StringComparison.Ordinal);
        return cut < 0 ? label : label[..cut];
    }

    // 同 ECommons .Loc(參數)：照出現順序換掉第一個 ??。
    private static string FillArg(string text, string? arg)
    {
        if (arg == null)
            return text;
        var at = text.IndexOf("??", StringComparison.Ordinal);
        return at < 0 ? text : text[..at] + arg + text[(at + 2)..];
    }
}
