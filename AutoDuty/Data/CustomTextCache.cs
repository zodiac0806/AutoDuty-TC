using System.Collections.Generic;
using System.Numerics;
using System.Runtime.CompilerServices;

namespace AutoDuty.Data
{
    /// <summary>
    /// 路徑清單每列文字段的快取：步驟顯示用到的欄位（含清單元素的參照）都沒變才沿用上次的結果，否則照 <see cref="Extensions.BuildCustomText"/> 重組。
    /// 契約：條件物件本身載入後不會就地改值（建置分頁只換整個步驟或參數清單）；字串不可變，比參照即可判斷換過沒有。
    /// 只在框架執行緒（繪製）使用。
    /// </summary>
    internal static class CustomTextCache
    {
        private sealed class Row
        {
            public bool                             IsCurrent;
            public ActionTag                        Tag;
            public string?                          Name;
            public Vector3                          Position;
            public string?                          Note;
            public PathActionFlags                  Flags;
            public bool                             HoldPosition;
            public List<string>?                    ArgsRef;
            public string[]                         Args  = [];
            public List<PathActionCondition>?       CondRef, WhileRef, UntilRef;
            public PathActionCondition[]            Cond  = [], While = [], Until = [];
            public List<(Vector4 color, string text)> Segments = [];
        }

        private static readonly ConditionalWeakTable<PathAction, Row> Rows = new();

        internal static int Rebuilds { get; private set; }

        internal static List<(Vector4 color, string text)> Get(PathAction pathAction, bool isCurrent)
        {
            if (Rows.TryGetValue(pathAction, out Row? row) && Matches(row, pathAction, isCurrent))
                return row.Segments;

            row ??= Rows.GetValue(pathAction, _ => new Row());
            row.IsCurrent    = isCurrent;
            row.Tag          = pathAction.Tag;
            row.Name         = pathAction.Name;
            row.Position     = pathAction.Position;
            row.Note         = pathAction.Note;
            row.Flags        = pathAction.Flags;
            row.HoldPosition = pathAction.HoldPosition;
            row.ArgsRef      = pathAction.Arguments;
            row.Args         = [.. pathAction.Arguments];
            row.CondRef      = pathAction.Conditions;
            row.Cond         = [.. pathAction.Conditions];
            row.WhileRef     = pathAction.ConditionsWhile;
            row.While        = [.. pathAction.ConditionsWhile];
            row.UntilRef     = pathAction.ConditionsUntil;
            row.Until        = [.. pathAction.ConditionsUntil];
            row.Segments     = Extensions.BuildCustomText(pathAction, isCurrent);
            Rebuilds++;
            return row.Segments;
        }

        private static bool Matches(Row row, PathAction a, bool isCurrent) =>
            row.IsCurrent == isCurrent &&
            row.Tag == a.Tag &&
            ReferenceEquals(row.Name, a.Name) &&
            row.Position == a.Position &&
            ReferenceEquals(row.Note, a.Note) &&
            row.Flags == a.Flags &&
            row.HoldPosition == a.HoldPosition &&
            SameElements(row.ArgsRef, row.Args, a.Arguments) &&
            SameElements(row.CondRef, row.Cond, a.Conditions) &&
            SameElements(row.WhileRef, row.While, a.ConditionsWhile) &&
            SameElements(row.UntilRef, row.Until, a.ConditionsUntil);

        private static bool SameElements<T>(List<T>? cachedRef, T[] cached, List<T> current) where T : class
        {
            if (!ReferenceEquals(cachedRef, current) || cached.Length != current.Count)
                return false;
            for (int i = 0; i < cached.Length; i++)
                if (!ReferenceEquals(cached[i], current[i]))
                    return false;
            return true;
        }
    }
}
