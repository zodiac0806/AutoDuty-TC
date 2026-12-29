using System;
using System.Collections.Generic;

namespace AutoDuty.Helpers;

/// <summary>
/// 依鍵節流的 log 閘門：每個鍵第一次必放行，之後每 intervalMs 毫秒放行一次；鍵數到上限時遇到新鍵就整張清空。
/// 任何執行緒都可呼叫：自帶字典＋鎖，鎖內只碰字典（刻意不用全插件共用、零同步的 EzThrottler）。
/// </summary>
internal sealed class KeyedLogThrottle(long intervalMs, int maxKeys)
{
    private readonly Dictionary<string, long> lastTimes = [];

    internal bool ShouldLog(string key)
    {
        long now = Environment.TickCount64;
        lock (lastTimes)
        {
            if (lastTimes.TryGetValue(key, out long last) && now - last < intervalMs)
                return false;
            if (lastTimes.Count >= maxKeys && !lastTimes.ContainsKey(key))
                lastTimes.Clear();
            lastTimes[key] = now;
            return true;
        }
    }
}
