using AutoDuty.Helpers;
using Dalamud.Plugin;
using ECommons.DalamudServices;
using ECommons.EzIpcManager;
using ECommons.IPC.Subscribers.AutoRetainer;
using ECommons.IPC.Subscribers.BossMod;
using ECommons.IPC.Subscribers.Gearsetter;
using ECommons.IPC.Subscribers.PandorasBox;
using ECommons.IPC.Subscribers.Vnavmesh;
using ECommons.IPC.Subscribers.YesAlready;
using ECommons.Reflection;
using FFXIVClientStructs.FFXIV.Client.UI.Misc;
using System;
using System.Collections.Generic;
using System.Numerics;
using System.Threading;
using WrathCombo.API;
using ApiConfigOption = WrathCombo.API.Enum.AutoRotationConfigOption;
using ApiDpsMode = WrathCombo.API.Enum.DPSRotationMode;
using ApiHealerMode = WrathCombo.API.Enum.HealerRotationMode;
using ApiSetResult = WrathCombo.API.Enum.SetResult;
#nullable disable

namespace AutoDuty.IPC
{
    using ECommons.GameFunctions;
    using Helpers;

    internal class IPCSubscriber_Common
    {
        /// <summary>清單裡有沒有同名且狀態為已載入的插件。任何執行緒可呼叫；清單快照新鮮時不配置記憶體。</summary>
        /// <remarks>
        /// 載入狀態每次即時讀，卸載一開始就回 false。已安裝清單最多每秒重抓一次，
        /// Dalamud 通知插件載入／卸載／更新時立即作廢 ⇒ 剛裝好或剛更新的插件最慢 1 秒看得到。
        /// </remarks>
        internal static bool IsReady(string pluginName)
        {
            if (CurrentInstalled().TryGetValue(pluginName, out var plugins))
            {
                foreach (var plugin in plugins)
                {
                    if (plugin.IsLoaded)
                        return true;
                }
            }
            return false;
        }

        private const long InstalledRefreshIntervalMs = 1000;

        /// <summary>依 InternalName 分組的已安裝清單。發布後不再改動，整份以一次參考指派換新。</summary>
        private sealed class InstalledSnapshot(Dictionary<string, IExposedPlugin[]> byName, long takenAt, int generation)
        {
            internal readonly Dictionary<string, IExposedPlugin[]> ByName = byName;
            internal readonly long TakenAt = takenAt;
            internal readonly int Generation = generation;
        }

        private static InstalledSnapshot _installed;
        private static int _installedGeneration;

        private static Dictionary<string, IExposedPlugin[]> CurrentInstalled()
        {
            // 世代要在讀清單之前取：讀到一半收到通知時，這份快照帶舊世代，下一次呼叫就會重抓。
            int generation = Volatile.Read(ref _installedGeneration);
            long now = Environment.TickCount64;
            var snapshot = Volatile.Read(ref _installed);
            if (snapshot != null && snapshot.Generation == generation && now - snapshot.TakenAt < InstalledRefreshIntervalMs)
                return snapshot.ByName;

            var byName = new Dictionary<string, IExposedPlugin[]>(snapshot?.ByName.Count ?? 0, StringComparer.Ordinal);
            try
            {
                foreach (var plugin in Svc.PluginInterface.InstalledPlugins)
                {
                    var name = plugin.InternalName;
                    if (name == null)
                        continue;
                    byName[name] = byName.TryGetValue(name, out var same) ? [.. same, plugin] : [plugin];
                }
            }
            catch (Exception ex)
            {
                byName.Clear();
                Svc.Log.Error($"讀取已安裝插件清單失敗，這一秒內把其他插件都當成沒載入：{ex}");
            }

            Volatile.Write(ref _installed, new InstalledSnapshot(byName, now, generation));
            return byName;
        }

        internal static void WatchInstalledPlugins() => Svc.PluginInterface.ActivePluginsChanged += OnActivePluginsChanged;

        internal static void StopWatchingInstalledPlugins() => Svc.PluginInterface.ActivePluginsChanged -= OnActivePluginsChanged;

        // Dalamud 從載入插件的執行緒、持著插件清單鎖時呼叫：只作廢快照，不在這裡讀清單。
        private static void OnActivePluginsChanged(IActivePluginsChangedEventArgs args) => Interlocked.Increment(ref _installedGeneration);

        /// <summary>同一個端點的故障訊息每 10 秒重印一次；節流表上限 64 鍵，避免端點名意外發散時無限成長。</summary>
        private static readonly KeyedLogThrottle ProviderFaultLog = new(10000, 64);

        /// <summary>
        /// 提供端的端點實作自己擲了例外（被 <c>Delegate.DynamicInvoke</c> 包成
        /// <see cref="System.Reflection.TargetInvocationException"/>）—— 寫一行給使用者看的說明。
        /// </summary>
        /// <remarks>
        /// <para>
        /// 🔴 寫 <c>Information</c>：這是要使用者回報的診斷。
        /// </para>
        /// <para>
        /// 🔴 節流用 <see cref="KeyedLogThrottle"/>（自帶字典＋鎖）而不是 <c>EzThrottler</c>：後者是整個外掛共用的靜態 <c>Dictionary</c>
        /// 且零同步，並行插入弄壞的是整張表 —— 連帶弄壞外掛裡所有模組的節流。
        /// </para>
        /// </remarks>
        internal static void ReportProviderFault(string pluginName, string endpoint, Exception ex)
        {
            if (!ProviderFaultLog.ShouldLog(endpoint))
                return;

            Exception inner = ex.InnerException ?? ex;
            Svc.Log.Information($"[IPC] {pluginName} 的「{endpoint}」端點自己擲了例外，這一次當成「沒有開始」處理：{inner.GetType().Name}: {inner.Message}。這通常代表對方那一側現在做不到這件事（例如導航網格還沒載入）；持續出現請連同這一行回報。");
        }

        internal static void DisposeAll(EzIPCDisposalToken[] _disposalTokens)
        {
            foreach (var token in _disposalTokens)
            {
                try
                {
                    token.Dispose();
                }
                catch (Exception ex)
                {
                    Svc.Log.Error($"Error while unregistering IPC: {ex}");
                }
            }
        }

        /// <summary>
        /// 卸載時收掉真的有東西要收的 <c>*_IPCSubscriber</c>。每一步各自 try/catch —— 其中一支擲例外
        /// 不可以讓後面幾支拆不掉。
        /// <para>
        /// 🔴 必須在 <c>ECommonsMain.Dispose()</c> <b>之前</b>呼叫：拆除要用到 Svc 的服務，
        /// ECommons 收掉之後就沒有東西可以 Unregister 了。
        /// </para>
        /// <para>
        /// 其餘的類只有訂閱端欄位，<c>EzIPC.Init</c> 不替它們產生 disposal token，沒有東西要拆；
        /// 往那些類加提供端或 <c>[EzIPCEvent]</c> 時，由 <c>ECommonsMain.Dispose()</c> 統一拆。
        /// </para>
        /// </summary>
        internal static void DisposeAllSubscribers()
        {
            SafeDispose(nameof(YesAlready_IPCSubscriber), YesAlready_IPCSubscriber.Dispose);
            SafeDispose(nameof(Wrath_IPCSubscriber), Wrath_IPCSubscriber.Dispose);
            SafeDispose(nameof(StopWatchingInstalledPlugins), StopWatchingInstalledPlugins);
        }

        private static void SafeDispose(string name, Action dispose)
        {
            try
            {
                dispose();
            }
            catch (Exception ex)
            {
                Svc.Log.Error($"Error while disposing {name}: {ex}");
            }
        }
    }
}
