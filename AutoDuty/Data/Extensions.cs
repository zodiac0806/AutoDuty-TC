using ECommons;
using Dalamud.Bindings.ImGui;
using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Numerics;

namespace AutoDuty.Data
{
    public static class Extensions
    {
        /// <summary>
        /// 畫一列路徑步驟的文字段（每段前 <c>SameLine(0, 0)</c>）；<paramref name="clickable"/> 時回傳這一幀是否被左鍵點到（且 Stage 為 0）。
        /// 文字段取自 <see cref="CustomTextCache"/>，步驟內容沒變就不重組字串。
        /// </summary>
        public static bool DrawCustomTextSegments(this PathAction pathAction, int index, bool clickable)
        {
            List<(Vector4 color, string text)> segments = CustomTextCache.Get(pathAction, index == Plugin.Indexer);
            bool clicked = false;
            for (int i = 0; i < segments.Count; i++)
            {
                ImGui.SameLine(0, 0);
                ImGui.TextColored(segments[i].color, segments[i].text);
                if (clickable && ImGui.IsItemClicked(ImGuiMouseButton.Left) && Plugin.Stage == 0)
                    clicked = true;
            }
            return clicked;
        }

        /// <summary>組一列的文字段（每次都新配置）。<paramref name="isCurrent"/>＝這一步是目前執行到的那一步。</summary>
        internal static List<(Vector4 color, string text)> BuildCustomText(PathAction pathAction, bool isCurrent)
        {
            List<(Vector4 color, string text)> results = [];

            var v4 = isCurrent ? new Vector4(0, 255, 255, 1) : (pathAction.Name.StartsWith("<--", StringComparison.InvariantCultureIgnoreCase) ? new Vector4(0, 255, 0, 1) : new Vector4(255, 255, 255, 1));

            if (pathAction.Tag.HasFlag(ActionTag.Comment))
            {
                results.Add((new Vector4(0, 1, 0, 1), pathAction.Note));
                return results;
            }
            if (!pathAction.Tag.HasAnyFlag(ActionTag.Revival) && pathAction.Tag != ActionTag.None)
            {
                results.Add((isCurrent ? v4 : new(1, 165 / 255f, 0, 1), $"{pathAction.Tag}"));
                results.Add((v4, "|"));
            }
            results.Add((v4, $"{pathAction.Name}"));
            results.Add((v4, "|"));
            results.Add((v4, $"{pathAction.Position.ToCustomString()}"));
            if (!pathAction.Arguments.All(x => x.IsNullOrEmpty()))
            {
                results.Add((v4, "|"));
                results.Add((v4, $"{pathAction.Arguments.ToCustomString()}"));
            }
            if (!pathAction.Note.IsNullOrEmpty())
            {
                results.Add((v4, "|"));
                results.Add((isCurrent ? v4 : new(0, 1, 0, 1), $"{pathAction.Note}"));
            }
            // 旗標會改變這一步的行為,和條件一樣要在列上看得見。
            if (pathAction.Flags != PathActionFlags.None)
                AddAccent(pathAction.Flags.ToCustomString());
            // 有條件的步驟會被整步跳過,這件事必須在列上看得見,不能只藏在 tooltip 或 log 裡。
            foreach (PathActionCondition condition in pathAction.Conditions)
                AddAccent(condition.Describe());
            if (pathAction.ConditionsWhile.Count != 0)
                AddAccent($"持續:{pathAction.ConditionsWhile.DescribeAll()}");
            if (pathAction.ConditionsUntil.Count != 0)
                AddAccent($"直到:{pathAction.ConditionsUntil.DescribeAll()}");
            if (pathAction.HoldPosition)
                AddAccent("站定:等待時暫停 BMR 閃避");
            return results;

            // 「|」再接一段：目前這一步沿用整列顏色，其餘用橘色。
            void AddAccent(string text)
            {
                results.Add((v4, "|"));
                results.Add((isCurrent ? v4 : new(1, 165 / 255f, 0, 1), text));
            }
        }

        /// <summary>條件清單的顯示字串（各條 <c>Describe()</c> 以「 &amp; 」連接），路線清單與 log 共用同一種寫法。</summary>
        internal static string DescribeAll(this IEnumerable<PathActionCondition> conditions) =>
            string.Join(" & ", conditions.Select(c => c.Describe()));

        public static string ToCustomString(this Enum T) => T.ToString().Replace("_", " ") ?? "";

        public static bool StartsWithIgnoreCase(this string str, string strsw) => str.StartsWith(strsw, StringComparison.OrdinalIgnoreCase);

        public static string ToCustomString(this List<string> strings, string delimiter = ",")
        {
            string outString = string.Empty;

            foreach (var stringIter in strings.Select((Value, Index) => (Value, Index)))
                outString += (stringIter.Index + 1) < strings.Count ? $"{stringIter.Value}{delimiter}" : $"{stringIter.Value}";

            return outString;
        }

        public static string ToCustomString(this PathAction pathAction) =>$"{(pathAction.Tag.HasAnyFlag(ActionTag.None, ActionTag.Treasure, ActionTag.Revival) ? "" : $"{pathAction.Tag.ToCustomString()}|")}{pathAction.Name}|{pathAction.Position.ToCustomString()}{(pathAction.Arguments.All(x => x.IsNullOrEmpty()) ? "" : $"|{pathAction.Arguments.ToCustomString()}")}{(pathAction.Note.IsNullOrEmpty() ? "" : $"|{pathAction.Note}")}{(pathAction.Flags == PathActionFlags.None ? "" : $"|{pathAction.Flags.ToCustomString()}")}{(pathAction.Conditions.Count == 0 ? "" : $"|{pathAction.Conditions.DescribeAll()}")}{(pathAction.ConditionsWhile.Count == 0 ? "" : $"|持續:{pathAction.ConditionsWhile.DescribeAll()}")}{(pathAction.ConditionsUntil.Count == 0 ? "" : $"|直到:{pathAction.ConditionsUntil.DescribeAll()}")}";

        public static string ToCustomString(this Vector3 vector3) => vector3.ToString("F2", CultureInfo.InvariantCulture).Trim('<', '>');

        public static List<string> ToConditional(this string conditionalString)
        {
            var list = new List<string>();
            var firstParse = conditionalString.Replace(" ", string.Empty).Split('(');
            if (firstParse.Length < 2) return list;
            var secondparse = firstParse[1].Split(")");
            if (secondparse.Length < 2) return list;
            var method = firstParse[0];
            var argument = secondparse[0];
            string? operatorValue;
            string? rightSideValue;
            if (secondparse[1][1] == '=')
            {
                operatorValue = $"{secondparse[1][0]}{secondparse[1][1]}";
                rightSideValue = secondparse[1].Replace(operatorValue, string.Empty);
            }
            else
            {
                operatorValue = $"{secondparse[1][0]}";
                rightSideValue = secondparse[1].Replace(operatorValue, string.Empty);
            }
            list.Add(method, argument, operatorValue, rightSideValue);
            return list;
        }


        public static bool TryGetVector3(this string vector3String, out Vector3 vector3)
        {
            vector3 = Vector3.Zero;
            var cul = CultureInfo.InvariantCulture;
            var strcomp = StringComparison.InvariantCulture;
            var splitString = vector3String.Replace(" ", string.Empty, strcomp).Replace("<", string.Empty, strcomp).Replace(">", string.Empty, strcomp).Split(",");

            if (splitString.Length < 3) return false;

            // 任一段不是數字就回 false(out 為零向量),不擲例外。
            if (!float.TryParse(splitString[0], NumberStyles.Float, cul, out var x)
                || !float.TryParse(splitString[1], NumberStyles.Float, cul, out var y)
                || !float.TryParse(splitString[2], NumberStyles.Float, cul, out var z))
                return false;

            vector3 = new(x, y, z);
            return true;
        }

        public static string ToName(this Sounds value)
        {
            return value switch
            {
                Sounds.None => "None",
                Sounds.Sound01 => "Sound Effect 1",
                Sounds.Sound02 => "Sound Effect 2",
                Sounds.Sound03 => "Sound Effect 3",
                Sounds.Sound04 => "Sound Effect 4",
                Sounds.Sound05 => "Sound Effect 5",
                Sounds.Sound06 => "Sound Effect 6",
                Sounds.Sound07 => "Sound Effect 7",
                Sounds.Sound08 => "Sound Effect 8",
                Sounds.Sound09 => "Sound Effect 9",
                Sounds.Sound10 => "Sound Effect 10",
                Sounds.Sound11 => "Sound Effect 11",
                Sounds.Sound12 => "Sound Effect 12",
                Sounds.Sound13 => "Sound Effect 13",
                Sounds.Sound14 => "Sound Effect 14",
                Sounds.Sound15 => "Sound Effect 15",
                Sounds.Sound16 => "Sound Effect 16",
                _ => "Unknown",
            };
        }
    }
}
