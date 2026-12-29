namespace AutoDuty.Updater;

/// <summary>
/// 路徑資料夾監看的去抖動：連續事件合併成一次重掃。最後一個事件之後靜默 <c>quietMs</c> 才放行；
/// 事件一直不停時，從第一個事件起最多等 <c>maxDelayMs</c> 就放行一次，不會永遠等下去。
/// </summary>
/// <remarks>執行緒安全（監看事件與計時器都在執行緒池上）。純邏輯、不碰 Dalamud；時間由呼叫端傳入。</remarks>
internal sealed class WatcherDebounce(long quietMs, long maxDelayMs)
{
    private readonly object _gate = new();
    private bool _pending;
    private long _firstEventMs;
    private long _lastEventMs;
    private int _events;

    /// <summary>記一個事件。回 true＝目前沒有待辦，呼叫端要排一個 <c>quietMs</c> 後的計時器。</summary>
    internal bool OnEvent(long nowMs)
    {
        lock (_gate)
        {
            _lastEventMs = nowMs;
            ++_events;
            if (_pending)
                return false;
            _pending = true;
            _firstEventMs = nowMs;
            return true;
        }
    }

    /// <summary>計時器到了。回 0＝現在重掃（<paramref name="merged"/>＝合併的事件數，帳已清）；大於 0＝再等這麼多毫秒。</summary>
    internal long OnTimer(long nowMs, out int merged)
    {
        lock (_gate)
        {
            merged = 0;
            if (!_pending)
                return 0;
            long wait = System.Math.Min(_lastEventMs + quietMs, _firstEventMs + maxDelayMs) - nowMs;
            if (wait > 0)
                return wait;
            merged = _events;
            _events = 0;
            _pending = false;
            return 0;
        }
    }
}
