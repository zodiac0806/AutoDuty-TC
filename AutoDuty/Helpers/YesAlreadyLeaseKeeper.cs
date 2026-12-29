using System;

namespace AutoDuty.Helpers;

/// <summary>
/// 向 YesAlready 押壓制租約的狀態機（取得、續約、交回、退回舊開關），純邏輯、不碰 Dalamud。
/// </summary>
/// <remarks>
/// 契約：傳進來的 IPC 委派<b>呼叫失敗要擲例外</b>（不包 SafeWrapper），這裡才分得出「回 false」和「沒叫到」；
/// <c>providerLoaded</c> 不可擲（<c>IPCSubscriber_Common.IsReady</c> 讀不到清單時自己回 false）。
/// 🔴 只有呼叫真的成功才算數：YesAlready 重新載入的空窗內叫不到，壓制側保留原租約、解除側記成待交回／待寫回，
/// 都由 <see cref="Tick"/> 節流重試。它重載會交接原租約，所以回來後先拿原租約續約或交回。
/// </remarks>
internal sealed class YesAlreadyLeaseKeeper(
    Func<bool> providerLoaded,
    Func<string, int, Guid> acquire,
    Func<Guid, int, bool> renew,
    Func<Guid, bool> release,
    Action<bool> setPluginEnabled,
    Func<long> now,
    Action<string> log,
    Action<string> warn,
    Action<string> chat)
{
    internal const string LeaseOwner = "AutoDuty";

    /// <summary>每次取得／續約要求的租期（5 分鐘）＝提供端的硬性上限；提供端是夾值不是拒絕，不可以要更多。</summary>
    internal const int LeaseMilliseconds = 300_000;

    /// <summary>續約間隔（30 秒）：要連續漏掉 9 次心跳租約才會真的過期。</summary>
    internal const int RenewIntervalMilliseconds = 30_000;

    /// <summary>叫不到 YesAlready（重新載入空窗、或還沒壓住／還沒交回）時的重試間隔。</summary>
    internal const int RetryMilliseconds = 3_000;

    /// <summary>由 <see cref="Engage"/>／<see cref="Disengage"/> 驅動：我們認為現在應該壓著。</summary>
    internal bool Suppressing { get; private set; }

    /// <summary>目前持有的租約；<see cref="Guid.Empty"/>＝沒有（想壓但還沒壓住時也是）。</summary>
    internal Guid Lease { get; private set; }

    /// <summary>
    /// 真的寫過 <c>SetPluginEnabled(false)</c>。解除時要寫回使用者的開關；一旦走了就不再升級成租約，
    /// 否則解除時只放開租約、開關永遠關著。
    /// </summary>
    internal bool LegacyEngaged { get; private set; }

    /// <summary>已解除但還沒交回成功的租約（心跳不再續它）；過了提供端的到期時刻就放掉不管。</summary>
    internal Guid PendingRelease { get; private set; }

    /// <summary>已解除但 <c>SetPluginEnabled(true)</c> 還沒寫回成功。</summary>
    internal bool PendingRestore { get; private set; }

    internal long NextAttemptAt { get; private set; }

    /// <summary>最後一次取得／續約成功時算出的提供端到期時刻。</summary>
    private long _leaseExpiresAt;

    private bool _unreachableNoted;
    private bool _fallbackNotified;

    internal bool HoldsLease => Suppressing && !LegacyEngaged && Lease != Guid.Empty;

    /// <summary>請 YesAlready 讓開。冪等；這一輪壓不住就交給 <see cref="Tick"/> 重試。</summary>
    internal void Engage()
    {
        if (Suppressing)
            return;

        Suppressing = true;
        _unreachableNoted = false;

        // 上一趟還沒交回／寫回的直接接著用：那把租約和關著的開關本來就是我們的。
        if (PendingRelease != Guid.Empty)
        {
            Lease = PendingRelease;
            PendingRelease = Guid.Empty;
            NextAttemptAt = 0;
            return;
        }

        if (PendingRestore)
        {
            PendingRestore = false;
            LegacyEngaged = true;
            return;
        }

        if (TryAcquire())
            return;

        FallBackToLegacy("YesAlready 沒有壓制租約端點（沒安裝或版本太舊）");
    }

    /// <summary>解除。冪等；叫不到 YesAlready 時記成待交回／待寫回，交給 <see cref="Tick"/>。</summary>
    internal void Disengage()
    {
        if (!Suppressing && PendingRelease == Guid.Empty && !PendingRestore)
            return;

        Suppressing = false;
        _unreachableNoted = false;

        if (Lease != Guid.Empty)
        {
            PendingRelease = Lease;
            Lease = Guid.Empty;
        }

        if (LegacyEngaged)
        {
            LegacyEngaged = false;
            PendingRestore = true;
        }

        NextAttemptAt = 0;
        TickPending();
    }

    /// <summary>續約心跳／待解除重試；每幀呼叫，內部自行節流。</summary>
    internal void Tick()
    {
        if (!Suppressing)
        {
            TickPending();
            return;
        }

        if (LegacyEngaged)
            return;

        if (now() < NextAttemptAt)
            return;

        if (!providerLoaded())
        {
            ScheduleRetry(Lease == Guid.Empty
                ? "YesAlready 沒有在載入中（可能正在重新載入），還沒壓住它"
                : $"YesAlready 沒有在載入中（可能正在重新載入），保留壓制租約 {Lease}");
            return;
        }

        NextAttemptAt = now() + RenewIntervalMilliseconds;

        if (Lease != Guid.Empty)
        {
            bool alive;
            try
            {
                alive = renew(Lease, LeaseMilliseconds);
            }
            catch
            {
                ScheduleRetry($"續約 YesAlready 壓制租約 {Lease} 時叫不到它，保留這把");
                return;
            }

            if (alive)
            {
                _leaseExpiresAt = now() + LeaseMilliseconds;
                if (_unreachableNoted)
                    log($"[AutoDuty] YesAlready 回來了，壓制租約 {Lease} 續約成功");
                _unreachableNoted = false;
                return;
            }

            log($"[AutoDuty] YesAlready 壓制租約 {Lease} 已經不在了，重新取得一把");
            Lease = Guid.Empty;
        }

        if (TryAcquire())
            return;

        FallBackToLegacy("原本的壓制租約失效、重新取得也失敗");
    }

    /// <summary>按「別的插件也會按」的窗之前當場確認租約還活著（順便續約）。回 false＝不准按。</summary>
    internal bool Confirm()
    {
        if (!HoldsLease)
            return false;

        bool alive;
        try
        {
            alive = renew(Lease, LeaseMilliseconds);
        }
        catch
        {
            alive = false;
        }

        if (alive)
        {
            _leaseExpiresAt = now() + LeaseMilliseconds;
            return true;
        }

        log($"[AutoDuty] 按窗前確認 YesAlready 壓制租約 {Lease} 已經不在了，這次不按");
        NextAttemptAt = 0;
        return false;
    }

    /// <summary>卸載時呼叫：還有沒做完的解除只記 log，不擲。</summary>
    internal void OnUnload()
    {
        if (PendingRestore)
            warn("[AutoDuty] 卸載時還沒把 YesAlready 的總開關寫回開啟（YesAlready 當時叫不到）；它可能仍是關閉的，請到 YesAlready 手動開啟");
        if (PendingRelease != Guid.Empty)
            log($"[AutoDuty] 卸載時還沒交回 YesAlready 壓制租約 {PendingRelease}，YesAlready 會在租期到時自己放掉");
    }

    private void TickPending()
    {
        if (PendingRelease == Guid.Empty && !PendingRestore)
            return;

        if (now() < NextAttemptAt)
            return;

        if (PendingRelease != Guid.Empty && now() >= _leaseExpiresAt)
        {
            log($"[AutoDuty] 待交回的 YesAlready 壓制租約 {PendingRelease} 已過租期，YesAlready 會自己放掉，不再交回");
            PendingRelease = Guid.Empty;
        }

        if (PendingRelease == Guid.Empty && !PendingRestore)
            return;

        if (!providerLoaded())
        {
            ScheduleRetry("解除壓制時 YesAlready 沒有在載入中（可能正在重新載入），稍後再交回租約／寫回開關");
            return;
        }

        if (PendingRelease != Guid.Empty)
        {
            var lease = PendingRelease;
            try
            {
                release(lease);
                PendingRelease = Guid.Empty;
                log($"[AutoDuty] 已交回 YesAlready 壓制租約 {lease}");
            }
            catch
            {
                // 留著，下一輪再交。
            }
        }

        if (PendingRestore)
        {
            try
            {
                setPluginEnabled(true);
                PendingRestore = false;
                log("[AutoDuty] 已把 YesAlready 的總開關寫回開啟");
            }
            catch
            {
                // 留著，下一輪再寫。
            }
        }

        if (PendingRelease != Guid.Empty || PendingRestore)
            ScheduleRetry("解除壓制時叫不到 YesAlready，稍後再交回租約／寫回開關");
        else
            _unreachableNoted = false;
    }

    private bool TryAcquire()
    {
        Guid lease;
        try
        {
            lease = acquire(LeaseOwner, LeaseMilliseconds);
        }
        catch
        {
            lease = Guid.Empty;
        }

        if (lease == Guid.Empty)
            return false;

        Lease = lease;
        _unreachableNoted = false;
        NextAttemptAt = now() + RenewIntervalMilliseconds;
        _leaseExpiresAt = now() + LeaseMilliseconds;
        log($"[AutoDuty] 已向 YesAlready 取得壓制租約 {lease}（{LeaseMilliseconds} 毫秒）");
        return true;
    }

    /// <summary>給不出租約時退回舊的開關寫入；<c>SetPluginEnabled(false)</c> 沒送到就排重試。第一次真的退回時在聊天欄提示（每次載入一次）。</summary>
    private void FallBackToLegacy(string reason)
    {
        log($"[AutoDuty] {reason}，退回舊的開關寫入");
        try
        {
            setPluginEnabled(false);
        }
        catch
        {
            ScheduleRetry("退回舊的開關寫入也沒叫到 YesAlready");
            return;
        }

        LegacyEngaged = true;
        if (!_fallbackNotified)
        {
            _fallbackNotified = true;
            chat($"YesAlready：{reason}，改用舊做法——直接關閉 YesAlready 的總開關讓它不搶按視窗；AutoDuty 停止時會再把它打開。");
        }
    }

    private void ScheduleRetry(string reason)
    {
        NextAttemptAt = now() + RetryMilliseconds;
        if (_unreachableNoted)
            return;
        _unreachableNoted = true;
        log($"[AutoDuty] {reason}，每 {RetryMilliseconds} 毫秒再試一次" + (Suppressing ? "（期間不按別的插件也會按的窗）" : ""));
    }
}
