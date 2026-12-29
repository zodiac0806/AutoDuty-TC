using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Text;
using System.Text.Json;
using AutoDuty.Windows;
using ECommons;
using ECommons.DalamudServices;

namespace AutoDuty.Helpers
{
    /// <summary>
    /// 「跳過目前步驟」按鈕的等待時間記憶。
    /// 跳過的是「Wait(等待 N 毫秒)」步驟時,把已經等掉的時間記進 <see cref="LearnedWaitStore"/>,下次跑到這一步就不用再等那麼久。
    /// </summary>
    internal static class StepSkipHelper
    {
        private const string ChatTag = "AutoDuty";

        /// <summary>
        /// 把 <paramref name="elapsedMs"/> 記成路徑檔中對應 Wait 步驟的等待時間(路徑檔本身不改)。
        /// 找不到唯一對應就整個不記,只在聊天視窗說明原因 —— 寧可不記,也不要記錯步。
        /// </summary>
        internal static void WriteBackWaitTime(int skippedIndex, PathAction step, int configuredMs, int elapsedMs)
        {
            // 照實寫回,不加緩衝、不取整;只做 1ms 下限與「不超過原值」的上限。
            int newMs = Math.Clamp(elapsedMs, 1, configuredMs);

            try
            {
                string filePath = Plugin.PathFile;

                if (filePath.IsNullOrEmpty() || !File.Exists(filePath))
                {
                    Fail("找不到目前的路徑檔");
                    return;
                }

                string json;
                using (StreamReader reader = new(filePath, Encoding.UTF8))
                    json = reader.ReadToEnd();

                PathFile pathFile = PathFile.Parse(json);

                if (pathFile.Actions.Count == 0)
                {
                    Fail("路徑檔裡讀不到任何步驟");
                    return;
                }

                if (!TryLocateOnDisk(pathFile.Actions, Plugin.Actions, skippedIndex, step, out int diskIndex, out string reason))
                {
                    Fail(reason);
                    return;
                }

                string newValue = newMs.ToString(CultureInfo.InvariantCulture);
                string fileName = Path.GetFileName(filePath);

                if (LearnedWaitStore.BuildEntry(fileName, pathFile.Actions, diskIndex, newValue) is not { } entry)
                {
                    Fail("這一步沒有等待參數");
                    return;
                }

                LearnedWaitStore.Shared.Remember(entry);

                // 記憶體裡的那一份也要跟著改。step 就是 Plugin.Actions[skippedIndex] 這個物件本身,而 LoadPath 只複製了 list
                // (Actions = [.. path.Actions]),元素還是 ContentPathsManager 快取的 DutyPath.Actions 裡的同一批 PathAction
                // ⇒ 改這一個物件,執行中的清單與路徑快取會同時生效,這一輪 session 內再跑同一條路徑就是新值。
                LearnedWaitStore.SetLearned(step, newValue);

                string msg = "已跳過等待並把該步等待改為 " + Seconds(newMs) + " 秒（原 " + Seconds(configuredMs) + " 秒）";
                Svc.Log.Information("[跳過步驟] " + msg + "，記進 " + LearnedWaitStore.StoreFileName + "(路線檔不改):" + fileName +
                                    "(步驟索引 執行中=" + skippedIndex + " 檔案=" + diskIndex + ",原值 " + entry.Original + "、第 " + entry.Ordinal + "/" + entry.Count + " 個)");
                Svc.Chat.Print(msg, ChatTag);
            }
            catch (Exception ex)
            {
                Svc.Log.Information("[跳過步驟] 寫回等待時間時發生例外:" + ex);
                Fail("寫入時發生例外，詳見 /xllog");
            }

            void Fail(string reason)
            {
                Svc.Log.Information("[跳過步驟] 已跳過但寫回失敗:" + reason);
                Svc.Chat.Print("已跳過但寫回失敗：" + reason, ChatTag);
            }
        }

        private static string Seconds(int ms) => (ms / 1000f).ToString("0.0", CultureInfo.InvariantCulture);

        /// <summary>
        /// 在磁碟上的步驟清單裡找出「執行清單第 <paramref name="memoryIndex"/> 步」對應的那一筆。
        /// </summary>
        /// <remarks>
        /// 🔴 不能直接把 Indexer 當成磁碟檔的索引:執行中的 <c>Plugin.Actions</c> 是載入當下的複本,
        /// 使用者可能在建置分頁增刪過步驟,多重路徑也可能選到別的檔。
        /// 先走「兩邊步驟數相同且同一索引身分相符」的快路徑;不成立時退回「數這是第幾個相同身分的步驟」。
        /// 兩邊相同身分的總數對不起來就判定歧義,不寫。
        /// </remarks>
        private static bool TryLocateOnDisk(List<PathAction> disk, List<PathAction> memory, int memoryIndex, PathAction step, out int diskIndex, out string reason)
        {
            diskIndex = -1;
            reason    = string.Empty;

            if (memoryIndex < 0 || memoryIndex >= memory.Count || !ReferenceEquals(memory[memoryIndex], step))
            {
                reason = "執行中的步驟清單已經變了";
                return false;
            }

            if (disk.Count == memory.Count && SameStep(disk[memoryIndex], step))
            {
                diskIndex = memoryIndex;
                return true;
            }

            // ordinal：step 是執行清單裡第幾個同身分的步驟(1 起算)
            (int ordinal, int memoryTotal) = LearnedWaitStore.OrdinalOf(memory, memoryIndex, a => SameStep(a, step));
            (int diskTotal, int nth)       = LearnedWaitStore.FindNth(disk, ordinal, a => SameStep(a, step));

            if (diskTotal == 0)
            {
                reason = "路徑檔裡找不到這一步";
                return false;
            }

            if (diskTotal != memoryTotal || ordinal <= 0 || nth < 0)
            {
                reason = "路徑檔與執行中的清單對不起來（檔案 " + diskTotal + " 筆、執行中 " + memoryTotal + " 筆相同步驟）";
                return false;
            }

            diskIndex = nth;
            return true;
        }

        /// <summary>步驟身分:名稱、座標、路徑檔裡原本的第一個參數(等待毫秒)全部相同才算同一步;疊上去的學到值不算身分。</summary>
        private static bool SameStep(PathAction a, PathAction b) =>
            a.Name.Equals(b.Name, StringComparison.OrdinalIgnoreCase) &&
            a.Position == b.Position &&
            LearnedWaitStore.OriginalArg0(a) is { } x && x == LearnedWaitStore.OriginalArg0(b);
    }
}
