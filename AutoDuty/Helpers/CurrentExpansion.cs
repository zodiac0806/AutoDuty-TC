using System.Collections.Generic;

namespace AutoDuty.Helpers
{
    /// <summary>從 ExVersion 表的列號決定「現行資料片」。純函式、不碰 Dalamud，給離線測試用。</summary>
    internal static class CurrentExpansion
    {
        /// <summary>表讀不到時的退回值（7.x＝黃金遺產）。</summary>
        internal const uint Fallback = 5;

        /// <returns>最大列號；序列為 null 或空時回 null（＝表讀不到，由呼叫端退回 <see cref="Fallback"/>）。</returns>
        internal static uint? MaxRowId(IEnumerable<uint>? rowIds)
        {
            if (rowIds == null)
                return null;

            uint? max = null;
            foreach (var id in rowIds)
                if (max == null || id > max)
                    max = id;
            return max;
        }
    }
}
