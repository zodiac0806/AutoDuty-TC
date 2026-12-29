using Dalamud.Game.ClientState.Objects.Types;
using FFXIVClientStructs.FFXIV.Client.Game;

namespace AutoDuty.Helpers
{
    /// <summary>敵對旗標亮著的 NPC 再問遊戲一次：是不是敵人（並肩作戰的友方 NPC 也可能亮著這個旗標）。</summary>
    internal static unsafe class GameEnemyCheck
    {
        /// <summary>
        /// 遊戲把它當敵人；判斷函式解不到＝true（只看旗標的舊判斷）。先過完便宜的條件再問。
        /// 只在框架執行緒呼叫，<paramref name="npc"/> 必須是同一幀剛從物件表拿到的。
        /// </summary>
        internal static bool IsEnemy(IBattleNpc npc) =>
            ActionManager.MemberFunctionPointers.ClassifyTarget == null ||
            ActionManager.ClassifyTarget((FFXIVClientStructs.FFXIV.Client.Game.Character.Character*)npc.Address) == ActionManager.TargetCategory.Enemy;
    }
}
