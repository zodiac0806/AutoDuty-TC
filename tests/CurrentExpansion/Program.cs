using AutoDuty.Helpers;

// 離線測：ContentHelper.CurrentExVersion 的純函式部分（ExVersion 列號 → 現行資料片）。
// 用法：dotnet run --project tests/CurrentExpansion

int checks = 0;
void Check(bool condition, string message)
{
    checks++;
    if (!condition) throw new Exception(message);
}

Check(CurrentExpansion.MaxRowId(new uint[] { 0, 1, 2, 3, 4, 5 }) == 5u, "台服 7.30 ExVersion 列 0..5 → 5");
Check(CurrentExpansion.MaxRowId(new uint[] { 0, 1, 2, 3, 4, 5, 6 }) == 6u, "新資料片加列後跟著變（寫死 5 時會錯）");
Check(CurrentExpansion.MaxRowId(new uint[] { 6, 0, 3 }) == 6u, "不依賴列順序");
Check(CurrentExpansion.MaxRowId(new uint[] { 0 }) == 0u, "只有 0 列時回 0，不是 null");
Check(CurrentExpansion.MaxRowId(Array.Empty<uint>()) == null, "空表 → null（呼叫端退回）");
Check(CurrentExpansion.MaxRowId(null) == null, "null → null（呼叫端退回）");
Check(CurrentExpansion.Fallback == 5u, "退回值＝7.x 現行資料片");

Console.WriteLine($"CurrentExpansion: {checks} checks passed");
