using System;

namespace AutoDuty.Helpers;

/// <summary>
/// 讀 vnavmesh <c>Path.NoProgressMsOwned</c> 決定「繼續等／停掉重算／放棄」;只吃數值、不碰遊戲狀態,可以離線驗。
/// </summary>
/// <remarks>
/// 讀值 0(沒路徑、vnav 認定可以不動、舊版 vnav 沒這支端點)永遠是 Wait＝與沒有這道閘門時相同。
/// 跨過門檻只算一次;讀值回到門檻下(例如重算後路徑清空)才會再算下一次。重算額度用完的下一次跨門檻才回 GiveUp。
/// </remarks>
internal sealed class NoProgressGate
{
    internal enum Verdict { Wait, Restart, GiveUp }

    internal readonly int ThresholdMs;
    internal readonly int MaxRestarts;

    internal int  Restarts { get; private set; }
    internal bool Tripped  { get; private set; }

    internal NoProgressGate(int thresholdMs, int maxRestarts)
    {
        ThresholdMs = Math.Max(1, thresholdMs); // 0 會讓「讀不到＝0」也跨門檻
        MaxRestarts = maxRestarts;
    }

    internal Verdict Observe(int noProgressMs)
    {
        if (noProgressMs < ThresholdMs)
        {
            Tripped = false;
            return Verdict.Wait;
        }
        if (Tripped)
            return Verdict.Wait;

        Tripped = true;
        if (Restarts >= MaxRestarts)
            return Verdict.GiveUp;
        Restarts++;
        return Verdict.Restart;
    }
}
