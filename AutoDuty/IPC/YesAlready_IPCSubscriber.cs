using Dalamud.Plugin.Ipc.Exceptions;
using ECommons.DalamudServices;
using ECommons.EzIpcManager;
using ECommons.IPC.Subscribers.AutoRetainer;
using ECommons.IPC.Subscribers.BossMod;
using ECommons.IPC.Subscribers.Gearsetter;
using ECommons.IPC.Subscribers.PandorasBox;
using ECommons.IPC.Subscribers.Vnavmesh;
using ECommons.IPC.Subscribers.YesAlready;
using FFXIVClientStructs.FFXIV.Client.Game;
using FFXIVClientStructs.FFXIV.Client.UI.Misc;
using System;
using System.Globalization;
using System.Numerics;
using System.Threading;
using System.Threading.Tasks;
using WrathCombo.API;
using ApiConfigOption = WrathCombo.API.Enum.AutoRotationConfigOption;
using ApiDpsMode = WrathCombo.API.Enum.DPSRotationMode;
using ApiHealerMode = WrathCombo.API.Enum.HealerRotationMode;
using ApiSetResult = WrathCombo.API.Enum.SetResult;
#nullable disable

// 門面層的共同規則（wrapper 明確傳入建構式等）見 IPCSubscriber.cs 檔頭。

namespace AutoDuty.IPC
{
    using ECommons.GameFunctions;
    using Helpers;

    /// <summary>
    /// YesAlready 門面。壓制改走<b>具名租約</b>，提供端給不了時退回舊的開關寫入。
    /// </summary>
    /// <remarks>
    /// 🔴🔴 <b>改用租約的理由＝舊的開關沒有主人。</b><c>SetPluginEnabled</c> 寫的是單一格全域
    /// 布林 <c>C.Enabled</c>，而 Questionable／SomethingNeedDoing 也寫同一格：AutoDuty 跑本
    /// 副本時巨集碰一下那個開關，離開副本時我們又無條件寫回 <see langword="true"/> ——
    /// 結果不是「整趟 YesAlready 一直開著搶按窗」就是「別人的壓制被我們掀掉」。<b>全程零訊息。</b>
    /// <para>
    /// 🔑 租約是<b>記名</b>的 refcount：我們只放開自己那一把，也完全不碰使用者的開關。
    /// 長時間的多輪本要靠 <see cref="Tick"/> 續約（提供端上限 5 分鐘）。
    /// </para>
    /// </remarks>
    internal static class YesAlready_IPCSubscriber
    {
        private static readonly YesAlreadyIPC Pkg = new(SafeWrapper.IPCException);

        /// <remarks>
        /// 狀態機在 <see cref="YesAlreadyLeaseKeeper"/>；這裡只接線。租約三支與 <c>SetPluginEnabled</c>
        /// 都用不包 SafeWrapper 的側車（叫不到要擲例外才分得出來）。
        /// </remarks>
        private static readonly YesAlreadyLeaseKeeper Keeper = new(
            () => IPCSubscriber_Common.IsReady("YesAlready"),
            (owner, ms) => YesAlreadyExtraIPC.AcquireSuppressionFor(owner, ms),
            (lease, ms) => YesAlreadyExtraIPC.RenewSuppressionFor(lease, ms),
            lease => YesAlreadyExtraIPC.ReleaseSuppression(lease),
            state => YesAlreadyExtraIPC.SetPluginEnabledStrict(state),
            () => Environment.TickCount64,
            msg => Svc.Log.Information(msg),
            msg => Svc.Log.Warning(msg),
            msg => Svc.Chat.Print(msg, "AutoDuty"));

        internal static bool IsEnabled => IPCSubscriber_Common.IsReady("YesAlready");

        /// <summary>手上真的握著一把續約中的壓制租約。舊開關路徑不算：寫了開關也確認不了 YesAlready 真的讓開。</summary>
        internal static bool HoldsSuppressionLease => Keeper.HoldsLease;

        /// <summary>
        /// 按「別的插件也會按」的窗之前當場向提供端確認租約還活著（順便續約）。回 false＝不准按。
        /// </summary>
        /// <remarks>失效時把心跳提前到下一幀，由 <see cref="Tick"/> 照原流程重取。</remarks>
        internal static bool ConfirmSuppressionLease() => Keeper.Confirm();

        public static bool IsPluginEnabled() => Pkg.IsPluginEnabled();

        internal static void Dispose() => Keeper.OnUnload();

        /// <summary>
        /// <paramref name="on"/>＝<see langword="false"/> 請 YesAlready 讓開；
        /// <see langword="true"/> 解除。冪等。
        /// </summary>
        public static void SetState(bool on)
        {
            if (on)
                Keeper.Disengage();
            else
                Keeper.Engage();
        }

        /// <summary>
        /// 續約心跳。由 <c>AutoDuty.Framework_Update</c> 每幀呼叫，內部自行節流。
        /// </summary>
        /// <remarks>
        /// 🔴 一輪多本可以跑好幾個小時，而租約上限只有 5 分鐘 ⇒ 不續約的話 YesAlready
        /// 會在副本跑到一半自己醒過來搶按窗。
        /// </remarks>
        internal static void Tick() => Keeper.Tick();
    }
}
