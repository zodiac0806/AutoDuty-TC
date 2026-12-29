// TC UI kit v1 —— 艦隊介面風格指南 v1 的標準元件。
// 全艦隊逐位元組相同：不要在插件裡改；改母本（~/.claude/tools/fleet/ui_kit/TcUiKit.cs）後整批同步。
// 只依賴 Dalamud API13；所有推／彈都在同一個方法內無條件成對。
#nullable enable
using System;
using System.Collections.Generic;
using System.Numerics;
using Dalamud.Bindings.ImGui;
using Dalamud.Interface;
using Dalamud.Interface.Colors;

namespace TcUiKit;

/// <summary>列上狀態的語氣。零值是 Unknown：預設是「不知道」，不是「沒事」。</summary>
internal enum TcTone
{
    Unknown = 0,
    Ok,
    Caution,
    Warning,
    Error,
}

internal static class TcUi
{
    public const int KitVersion = 1;

    /// <summary>出廠字級 16 px 下的設計像素換成目前字級像素。Dalamud Window 的 Size／SizeConstraints 不可用（框架會再乘 GlobalScale）。</summary>
    public static float Px(float designPx) => designPx * ImGui.GetFontSize() / 16f;

    /// <summary>tooltip 換行寬：35 個字高，與 Dalamud／ECommons 的 HelpMarker 相同。</summary>
    public static float TooltipWrap => ImGui.GetFontSize() * 35f;

    /// <summary>上一個元件是否被滑鼠指著；停用中也算。</summary>
    public static bool Hovered() => ImGui.IsItemHovered(ImGuiHoveredFlags.AllowWhenDisabled);

    /// <summary>畫灰色 ⓘ，回傳是否被指著；呼叫端在回傳 true 時才組說明字串。</summary>
    public static bool InfoMarker(bool sameLine = true, bool clickable = false)
    {
        if (sameLine)
            ImGui.SameLine();
        ImGui.PushFont(UiBuilder.IconFont);
        ImGui.TextDisabled(FontAwesomeIcon.InfoCircle.ToIconString());
        ImGui.PopFont();
        var hovered = Hovered();
        if (hovered && clickable)
            ImGui.SetMouseCursor(ImGuiMouseCursor.Hand);
        return hovered;
    }

    /// <summary>說明已是現成字串（常數或不帶參數的 .Loc()）時的簡寫。</summary>
    public static void InfoMarker(string text, bool sameLine = true)
    {
        if (InfoMarker(sameLine))
            Tooltip(text);
    }

    public static void HoverTip(string text)
    {
        if (Hovered())
            Tooltip(text);
    }

    public static void Tooltip(string text)
    {
        using var tip = BeginTooltip();
        ImGui.TextUnformatted(text);
    }

    /// <summary>開一個全亮、依字級換行的 tooltip；用 using 收尾。</summary>
    public static TooltipScope BeginTooltip() => new(true);

    public readonly ref struct TooltipScope
    {
        private readonly bool active;

        internal TooltipScope(bool begin)
        {
            active = begin;
            if (!begin)
                return;
            ImGui.PushStyleVar(ImGuiStyleVar.Alpha, 1f); // 停用區段裡打開的說明也要全亮
            ImGui.BeginTooltip();
            ImGui.PushTextWrapPos(TooltipWrap);
        }

        public void Dispose()
        {
            if (!active)
                return;
            ImGui.PopTextWrapPos();
            ImGui.EndTooltip();
            ImGui.PopStyleVar();
        }
    }

    /// <summary>長篇說明視窗（Artisan 素材表樣式）。OpenPopup 要在同一個 ID 堆疊下呼叫。</summary>
    public static HelpWindowScope BeginHelpWindow(string popupId, string closeLabel)
    {
        var display = ImGui.GetIO().DisplaySize;
        ImGui.SetNextWindowSize(new Vector2(MathF.Min(Px(1024f), display.X * 0.9f), 0f));
        ImGui.SetNextWindowPos(display / 2f, ImGuiCond.Always, new Vector2(0.5f, 0.5f));
        var open = ImGui.BeginPopup(popupId,
            ImGuiWindowFlags.AlwaysAutoResize | ImGuiWindowFlags.NoMove | ImGuiWindowFlags.NoResize | ImGuiWindowFlags.Modal);
        return new HelpWindowScope(open, closeLabel);
    }

    public readonly ref struct HelpWindowScope
    {
        public readonly bool Open;
        private readonly string closeLabel;

        internal HelpWindowScope(bool open, string closeLabel)
        {
            Open = open;
            this.closeLabel = closeLabel;
        }

        public void Dispose()
        {
            if (!Open)
                return;
            ImGui.Spacing();
            if (ImGui.Button(closeLabel, new Vector2(-1f, 0f)))
                ImGui.CloseCurrentPopup();
            ImGui.EndPopup();
        }
    }

    /// <summary>說明視窗裡的長條目：圓點＋在視窗寬內換行（BulletText 不換行）。</summary>
    public static void Bullet(string text)
    {
        ImGui.Bullet();
        ImGui.SameLine();
        ImGui.TextWrapped(text);
    }

    /// <summary>說明展開時的畫法：灰字、在可用寬度內換行。</summary>
    public static void Wrapped(string text)
    {
        ImGui.PushTextWrapPos(0f);
        ImGui.TextDisabled(text);
        ImGui.PopTextWrapPos();
    }

    /// <summary>
    /// 可收合的固定說明：平常一個 ⓘ（指著看全文、點一下就地展開，單項展開只存記憶體）；
    /// showAll（「顯示全部說明」）為真時直接展開。狀態、警告、「不知道」不可用這個收。
    /// </summary>
    public static void FoldText(string text, HashSet<string> expanded, bool showAll, bool sameLine = true)
    {
        if (string.IsNullOrEmpty(text))
            return;
        if (showAll)
        {
            Wrapped(text);
            return;
        }
        var open = expanded.Contains(text);
        if (InfoMarker(sameLine, clickable: true) && !open)
            Tooltip(text);
        if (ImGui.IsItemClicked())
        {
            if (!expanded.Remove(text))
                expanded.Add(text);
            open = !open;
        }
        if (open)
            Wrapped(text);
    }

    /// <summary>列最左的展開箭頭（透明底）；locked＝「顯示全部說明」開著，固定朝下且按不動。</summary>
    public static bool ExpandArrow(string id, bool open, bool locked)
    {
        if (locked)
            ImGui.BeginDisabled();
        ImGui.PushStyleColor(ImGuiCol.Button, Vector4.Zero);
        var clicked = ImGui.ArrowButton(id, open ? ImGuiDir.Down : ImGuiDir.Right);
        ImGui.PopStyleColor();
        if (locked)
            ImGui.EndDisabled();
        return clicked && !locked;
    }

    /// <summary>固定編號：在 columnWidth 內靠右對齊；known＝false 時畫成橘色（「#?」要看得見）。</summary>
    public static bool NumberLabel(string label, float columnWidth, bool known)
    {
        var width = ImGui.CalcTextSize(label).X;
        if (columnWidth > width)
            ImGui.SetCursorPosX(ImGui.GetCursorPosX() + columnWidth - width);
        if (known)
            ImGui.TextDisabled(label);
        else
            ImGui.TextColored(ToneColor(TcTone.Warning), label);
        return Hovered();
    }

    public static Vector4 ToneColor(TcTone tone) => tone switch
    {
        TcTone.Ok => ImGuiColors.HealerGreen,
        TcTone.Caution => ImGuiColors.DalamudYellow,
        TcTone.Warning => ImGuiColors.DalamudOrange,
        TcTone.Error => ImGuiColors.DalamudRed,
        _ => ImGuiColors.DalamudGrey3,
    };

    /// <summary>列上狀態字：Unknown 用主題的停用灰，其他依語氣上色。回傳是否被指著（呼叫端再出「為什麼」）。</summary>
    public static bool Status(TcTone tone, string text, bool sameLine = false)
    {
        if (sameLine)
            ImGui.SameLine();
        if (tone == TcTone.Unknown)
            ImGui.TextDisabled(text);
        else
            ImGui.TextColored(ToneColor(tone), text);
        return Hovered();
    }
}
