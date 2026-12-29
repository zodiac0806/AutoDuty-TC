using AutoDuty.Helpers;
using Dalamud.Bindings.ImGui;
using Dalamud.Interface.Utility.Raii;
using ECommons.LanguageHelpers;
using System;

namespace AutoDuty.Windows;

/// <summary>設定頁頂端的搜尋：只決定各區段標題怎麼畫、內容畫不畫，不讀也不寫任何設定值。</summary>
/// <remarks>
/// 搜尋字只放記憶體、不存檔；比對結果只在輸入改變時重算，每幀只讀陣列。只在繪製執行緒用。
/// 過濾只做到區段層級：區段內 Columns／Disabled／Indent 交錯，逐列跳過容易漏掉復原。
/// </remarks>
public static partial class ConfigTab
{
    private static readonly byte[] searchBuffer = new byte[128];
    private static string searchRaw = string.Empty;
    private static string[] searchTerms = [];
    private static readonly int[] searchHits = new int[ConfigSearchIndex.SectionCount];
    private static readonly string?[] searchHeaderLabels = new string?[ConfigSearchIndex.SectionCount];
    private static int searchTotal;
    private static ConfigSearchIndex? searchIndex;

    private static bool Searching => searchTerms.Length > 0;

    private static void DrawSearchBox()
    {
        var style = ImGui.GetStyle();
        var clearLabel = "Clear".Loc();
        var clearWidth = ImGui.CalcTextSize(clearLabel).X + style.FramePadding.X * 2;
        ImGui.SetNextItemWidth(Math.Max(120f * ImGui.GetFontSize() / 16f, ImGui.GetContentRegionAvail().X - clearWidth - style.ItemSpacing.X));
        if (ImGui.InputTextWithHint("###AutoDutyConfigSearch", "Search settings by name or description".Loc(), searchBuffer))
            ApplySearch(ReadSearchBuffer());
        if (ImGui.IsItemHovered())
            ImGui.SetTooltip(("Expands only the sections that have an option whose name or description contains the text; " +
                              "separate words with spaces to require all of them in the same option.\n" +
                              "The other sections are greyed out. While searching, clicking a section title does nothing; " +
                              "clearing the search brings every section back to how you left it.\n" +
                              "The count also includes options that only show up after the option above them is ticked.\n" +
                              "The search text is not saved.").Loc());

        ImGui.SameLine();
        // 不用 ImRaii.Disabled：空字串是常態，每幀都會多配一個結束物件。
        var empty = searchRaw.Length == 0;
        if (empty)
            ImGui.BeginDisabled();
        ImGui.PushID("AutoDutyConfigSearchClear");
        var clear = ImGui.Button(clearLabel);
        ImGui.PopID();
        if (empty)
            ImGui.EndDisabled();

        if (clear)
        {
            Array.Clear(searchBuffer);
            ApplySearch(string.Empty);
        }

        if (Searching && searchTotal == 0)
            ImGui.TextDisabled("No settings match the search.".Loc());
    }

    private static string ReadSearchBuffer()
    {
        var length = Array.IndexOf(searchBuffer, (byte)0);
        if (length < 0)
            length = searchBuffer.Length;
        return System.Text.Encoding.UTF8.GetString(searchBuffer, 0, length);
    }

    private static void ApplySearch(string raw)
    {
        if (string.Equals(raw, searchRaw, StringComparison.Ordinal))
            return;
        searchRaw = raw;
        searchTerms = SettingsSearchMatch.Terms(raw);
        Array.Clear(searchHeaderLabels);
        if (searchTerms.Length == 0)
        {
            Array.Clear(searchHits);
            searchTotal = 0;
            return;
        }

        // 第一次搜尋才建：那時 Localization.Init 早已跑過，譯文一定在。
        searchIndex ??= ConfigSearchIndex.Build(ConfigSearchTable.Sections, s => s.Loc());
        searchTotal = searchIndex.Count(searchTerms, searchHits);
        for (var i = 0; i < searchHits.Length; i++)
        {
            if (searchHits[i] > 0)
                searchHeaderLabels[i] = searchIndex.Title((ConfigSearchSection)i) + "(?? matching)".Loc(searchHits[i]);
        }
    }

    /// <summary>
    /// 畫區段標題，回傳內容要不要畫。沒在搜尋＝照舊切換 <paramref name="open"/>；搜尋中有符合＝當成展開、
    /// 標題接符合數，沒符合＝標題灰掉、內容不畫。搜尋中一律不寫回 <paramref name="open"/>，清空後回到搜尋前的開合。
    /// </summary>
    /// <remarks>呼叫端在區段內容的任何 push 之前用回傳值決定整段畫或不畫，和使用者自己收合走同一條路。</remarks>
    private static bool SearchSectionHeader(ConfigSearchSection section, string title, ref bool open)
    {
        if (!Searching)
        {
            ImGuiHelper.SectionHeaderAlwaysEnabled(title, ref open);
            return open;
        }

        var i = (int)section;
        var matched = searchHits[i] > 0;
        var shown = matched;
        using (ImRaii.PushColor(ImGuiCol.Text, ImGui.GetColorU32(ImGuiCol.TextDisabled), !matched))
            ImGuiHelper.SectionHeaderAlwaysEnabled(matched ? searchHeaderLabels[i] ?? title : title, ref shown);
        return matched;
    }
}
