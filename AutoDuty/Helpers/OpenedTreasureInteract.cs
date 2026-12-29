using Dalamud.Game.ClientState.Objects.Types;
using ECommons.DalamudServices;
using System;
using System.Collections.Generic;
using CsGameObject = FFXIVClientStructs.FFXIV.Client.Game.Object.GameObject;
using CsObjectKind = FFXIVClientStructs.FFXIV.Client.Game.Object.ObjectKind;
using CsTreasure = FFXIVClientStructs.FFXIV.Client.Game.Object.Treasure;

namespace AutoDuty.Helpers
{
    // 本檔假設與契約：
    // - 「寶箱已開就把互動當作完成」：只認一般副本寶箱（CofferKind＝DungeonRaid）且 Treasure.Flags 已開位元亮著。
    //   個人戰利品等其他種類一律照舊互動（沒有實機佐證）；讀錯或不是寶箱＝照舊互動，只會退回舊行為。
    // - 只在框架執行緒、物件剛由 id 重查出來的同一幀呼叫；不保存物件或指標，跨幀只留 id 與時間。
    internal static class OpenedTreasureInteract
    {
        internal sealed class Attempt
        {
            public long StartMs = -1;
            public long FirstInteractMs = -1;
        }

        private const int LoggedCapacity = 256;
        private static readonly HashSet<ulong> Logged = [];

        internal static unsafe bool IsOpenedDungeonCoffer(IGameObject o)
        {
            var obj = (CsGameObject*)o.Address;
            if (obj == null || obj->ObjectKind != CsObjectKind.Treasure)
                return false;
            var treasure = (CsTreasure*)obj;
            return treasure->CofferKind == CsTreasure.TreasureKind.DungeonRaid
                && (treasure->Flags & CsTreasure.TreasureFlags.Opened) != 0;
        }

        internal static void LogFinished(IGameObject o, Attempt attempt)
        {
            if (Logged.Count >= LoggedCapacity)
                Logged.Clear();
            if (!Logged.Add(o.GameObjectId))
                return;
            var now = Environment.TickCount64;
            var detail = attempt.FirstInteractMs >= 0
                ? $"距第一次互動 {now - attempt.FirstInteractMs} 毫秒"
                : $"這一步還沒互動過（寶箱在這之前就開了），距這一步開始 {(attempt.StartMs >= 0 ? now - attempt.StartMs : 0)} 毫秒";
            Svc.Log.Information($"[寶箱互動] 寶箱 DataId {o.BaseId}（物件 {o.GameObjectId:X}）已開，互動當作完成、往下走：{detail}");
        }
    }
}
