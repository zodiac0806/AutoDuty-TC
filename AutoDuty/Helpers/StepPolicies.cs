namespace AutoDuty.Helpers
{
    /// <summary>
    /// 路徑推進的純判斷（不碰遊戲狀態、不寫 log），呼叫端負責取值與動作；離線探針直接測這裡。
    /// </summary>
    internal static class StepPolicies
    {
        /// <summary>
        /// 離開條件第 <paramref name="failures"/> 次不成立之後，是否該放棄重做、停下求助。
        /// <paramref name="maxRedo"/> 為 0（含負值）＝不限，永遠重做。
        /// </summary>
        internal static bool ShouldGiveUpRedo(int failures, int maxRedo) => maxRedo > 0 && failures > maxRedo;

        /// <summary>卡住處理第 4 階可不可以跳過這一步。首領步驟不跳：跳過＝副本打不完，後面整段路線都白走。</summary>
        internal static bool StuckSkipAllowed(string? stepName) =>
            !string.Equals(stepName, "Boss", System.StringComparison.OrdinalIgnoreCase);

        /// <summary>路線跑到底時，是否該當成「卡住要人接手」而不是「全部跑完」：這一場自動跳過步驟、而副本沒完成。</summary>
        internal static bool PathEndNeedsHelp(int autoSkippedSteps, bool dutyComplete) => autoSkippedSteps > 0 && !dutyComplete;

        /// <summary>
        /// 跳過計時中的 Wait 時要不要把已等時間記成這一步的等待（LearnedWaitStore）。只有使用者「單獨」跳過才寫：
        /// 前一次或下一次跳步落在 <paramref name="quietMs"/> 內＝快轉／連續跳步，寫回會把機關等待砍到不夠用。
        /// </summary>
        /// <param name="previousSkipAgoMs">距上一次跳步的毫秒數;-1＝沒有上一次。</param>
        /// <param name="nextSkipWithinMs">之後多久又跳步;-1＝還沒看到下一次。</param>
        internal static bool ShouldWriteBackWait(bool userInitiated, long previousSkipAgoMs, long nextSkipWithinMs, int quietMs) =>
            userInitiated &&
            !(previousSkipAgoMs >= 0 && previousSkipAgoMs < quietMs) &&
            !(nextSkipWithinMs >= 0 && nextSkipWithinMs < quietMs);

        /// <summary>
        /// 「按開關叫出首領」的步驟做完了沒。只認首領自己：在場而且已開戰或已倒下。
        /// 玩家在戰鬥中不算數（可能是路上的小怪），首領在場但沒開戰也不算（開關可能還沒按）。
        /// </summary>
        internal static bool BossSwitchDone(bool bossPresent, bool bossInCombat, bool bossDead) => bossPresent && (bossInCombat || bossDead);

        /// <summary>不退本的收尾（最後一輪、沒勾自動離開）要不要先等路線跑完：副本完成事件可能在最後一王的撿寶之前進來。</summary>
        internal static bool StopShouldWaitForPath(bool navigating, int indexer, int count) => navigating && count > 0 && indexer < count;

        /// <summary>王步驟打完沒打下來時最多再重來幾次，用完就停在這一步。</summary>
        internal const int BossStepMaxRetries = 2;

        /// <summary>
        /// 王步驟脫戰後，這隻王算不算打完。脫戰、逾時、物件不見都不單獨算數。
        /// 選中的王還在且活著：可選取＝沒打完；打過之後變成不可選取＝劇情退場，算完。
        /// 選中的王不在（或根本沒選到）：王點附近還有活著的首領＝沒打完，否則放行（中途續跑）。
        /// </summary>
        internal static bool BossStepDone(bool dutyComplete, bool sawChosenDead, bool chosenPresentAlive, bool chosenTargetable, bool engaged, bool liveBossNearPoint)
        {
            if (dutyComplete || sawChosenDead)
                return true;
            if (chosenPresentAlive)
                return engaged && !chosenTargetable;
            return !liveBossNearPoint;
        }

        /// <summary>
        /// 等開關變成可選取時，可不可以不等、直接當成做完。要有「門已經開了」的證據才跳；
        /// 只是暫時不可選取（<paramref name="doorOpened"/> 為 false，含讀不到）就繼續等。
        /// </summary>
        internal static bool SpentSwitchSkippable(bool inCombat, bool switchTargetable, bool doorOpened) => !inCombat && !switchTargetable && doorOpened;

        internal enum MovementHold { Hold, NotHoldStep, NotWaiting, CapReached, Dead, LowHp, Fulfilled, Attacked }

        /// <summary>
        /// 站定等待（路徑步驟 holdPosition）這一幀要不要請 BMR 暫停自動移動與閃避。
        /// 只在 Wait 計時已起算、未結束、起算後 <paramref name="maxHoldMs"/> 內才要；死亡、血量比低於 <paramref name="minHpRatio"/>、
        /// 有敵人正以玩家為目標、離開條件已成立都不要。
        /// </summary>
        /// <param name="waitEndTick">Wait 計時的結束時刻(TickCount64);0＝沒在計時。</param>
        /// <param name="attacked">有活著的敵人以玩家為目標：血量門檻只算了機關的一發，另有怪在打就不站著吃。</param>
        internal static MovementHold DecideMovementHold(bool holdStepInAction, long nowMs, long waitEndTick, int waitDurationMs, int maxHoldMs,
                                                        bool playerAlive, uint curHp, uint maxHp, float minHpRatio, bool untilFulfilled, bool attacked)
        {
            if (!holdStepInAction)
                return MovementHold.NotHoldStep;
            if (waitEndTick == 0 || nowMs >= waitEndTick)
                return MovementHold.NotWaiting;
            if (nowMs - (waitEndTick - waitDurationMs) >= maxHoldMs)
                return MovementHold.CapReached;
            if (!playerAlive || curHp == 0)
                return MovementHold.Dead;
            // maxHp 為 0 時讀不到血量＝當作不夠（照常閃）。
            if (maxHp == 0 || (float)curHp / maxHp < minHpRatio)
                return MovementHold.LowHp;
            if (attacked)
                return MovementHold.Attacked;
            return untilFulfilled ? MovementHold.Fulfilled : MovementHold.Hold;
        }
    }
}
