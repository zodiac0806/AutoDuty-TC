using AutoDuty.Windows;
using ECommons.DalamudServices;
using ECommons.LanguageHelpers;
using System;
using System.Collections.Concurrent;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;

namespace AutoDuty.Updater
{
    using System.Collections.Generic;

    public class Patcher
    {
        internal static ActionState PatcherState => PatcherTask != null && !PatcherTask.IsCompleted && !PatcherTask.IsCanceled && !PatcherTask.IsFaulted ? ActionState.Running : ActionState.None;
            
        internal static Task<bool>? PatcherTask = null;

        // 只在卸載時取消;插件重載是新的組件,這個欄位跟著重建。
        private static readonly CancellationTokenSource UnloadCts = new();

        internal static void CancelForUnload() => UnloadCts.Cancel();

        internal static void Patch(bool skipMD5 = false, bool startup = false)
        {
            if (PatcherTask == null && (!startup || ConfigurationMain.Instance.UpdatePathsOnStartup))
            {
                PatcherTask = Task.Run(() => PatchTask(skipMD5));
                PatcherTask.ContinueWith(t => {
                    OnPatcherTaskCompleted(t.IsCompletedSuccessfully);
                });
            }
        }

        private static void OnPatcherTaskCompleted(bool success)
        {
            if (PatcherTask != null && success && PatcherTask.Result)
                Svc.Log.Info("Patching Complete");
            PatcherTask = null;
        }

        public static async Task<bool> PatchTask(bool skipMD5)
        {
            Svc.Log.Info("Patching Started");
            try
            {
                // 檔名不分大小寫：Windows 覆寫既有檔時沿用舊檔名的大小寫，區分大小寫比對會讓那個檔每次啟動都重下載。
                var localFileInfos = Plugin.PathsDirectory.EnumerateFiles("*.json", SearchOption.AllDirectories);
                var localFilesDictionary = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
                foreach (var fileInfo in localFileInfos)
                    localFilesDictionary.TryAdd(fileInfo.Name, BitConverter.ToString(FileHelper.CalculateMD5(fileInfo.FullName)).Replace("-", ""));
                var list = await GitHubHelper.GetPathFileListAsync();
                if (list == null) return false;

                HashSet<string> doNotUpdatePathFiles = new(ConfigurationMain.Instance.GetCurrentConfig.DoNotUpdatePathFiles, StringComparer.OrdinalIgnoreCase);

                await CleanupRemovedPathFilesAsync(list, doNotUpdatePathFiles);

                var downloadList = list.Where(kvp => !doNotUpdatePathFiles.Contains(kvp.Key) && (!localFilesDictionary.ContainsKey(kvp.Key) || !localFilesDictionary[kvp.Key].Equals(kvp.Value, StringComparison.OrdinalIgnoreCase)));

                foreach (var file in downloadList)
                {
                    if (UnloadCts.IsCancellationRequested)
                    {
                        Svc.Log.Information("Patching stopped: plugin is unloading");
                        return false;
                    }

                    // 來源與 md5s.json 必須是同一個 repo/分支,否則雜湊永遠對不上、每次都重下載。
                    var result = await GitHubHelper.DownloadFileAsync($"{GitHubHelper.PathRepoBaseUrl}AutoDuty/Paths/{file.Key}",$"{Plugin.PathsDirectory.FullName}/{file.Key}");
                    var logger = result ? $"Succesfully downloaded: {file.Key}" : $"Failed to download: {file.Key}";
                    Svc.Log.Info(logger);
                }
                return true;
            }
            catch (Exception ex)
            {
                Svc.Log.Error($"error patching path files: {ex}");
                return false;
            }
        }

        // 使用者自建的路徑檔每個檔名每次載入只記一次。
        private static readonly ConcurrentDictionary<string, byte> UserCreatedLogged = new(StringComparer.OrdinalIgnoreCase);

        /// <summary>
        /// 刪掉路線庫已移除的舊路徑檔（本機改過的也刪）。破壞性動作:只在拿到非空的現行清單與已刪清單時做,
        /// 任何一份拿不到就整段跳過;失敗不影響後面的下載。
        /// </summary>
        private static async Task CleanupRemovedPathFilesAsync(Dictionary<string, string> currentList, HashSet<string> doNotUpdatePathFiles)
        {
            try
            {
                if (currentList.Count == 0)
                {
                    Svc.Log.Information("Path repo list is empty; skipping removed path cleanup");
                    return;
                }

                List<string>? removed = await GitHubHelper.GetRemovedPathFileListAsync();
                if (removed == null)
                    return;

                // 正在跑的路線檔不刪:跑到一半換掉底下的檔沒有好處,下次更新再清。
                string pathFile = Plugin.PathFile;
                string? inUse = Plugin.States != PluginState.None && !string.IsNullOrEmpty(pathFile) ? Path.GetFileName(pathFile) : null;

                RemovedPathCleanup.Result result = RemovedPathCleanup.Run(Plugin.PathsDirectory, currentList.Keys, removed, doNotUpdatePathFiles,
                                                                          inUse, () => UnloadCts.IsCancellationRequested);

                foreach (RemovedPathCleanup.Entry entry in result.Entries)
                {
                    switch (entry.Kind)
                    {
                        case RemovedPathCleanup.Kind.ProtectedByUser:
                            Svc.Log.Information($"Removed path cleanup: kept '{entry.FileName}' (listed in Do Not Update path files)");
                            break;
                        case RemovedPathCleanup.Kind.InUse:
                            Svc.Log.Information($"Removed path cleanup: kept '{entry.FileName}' for now (loaded by the running duty)");
                            break;
                        case RemovedPathCleanup.Kind.UserCreated:
                            if (UserCreatedLogged.TryAdd(entry.FileName, 0))
                                Svc.Log.Information($"Removed path cleanup: '{entry.FileName}' was never in the path repo; treating it as user-created and leaving it alone");
                            break;
                    }
                }

                foreach (string name in result.Deleted)
                    Svc.Log.Information($"Removed path cleanup: deleted '{name}' (no longer in the path repo)");
                foreach ((string name, string error) in result.Failed)
                    Svc.Log.Warning($"Removed path cleanup: failed to delete '{name}': {error}");
                if (result.Cancelled)
                    Svc.Log.Information("Removed path cleanup stopped: plugin is unloading");

                int deleted = result.Deleted.Count;
                if (deleted > 0)
                    _ = Svc.Framework.RunOnFrameworkThread(() => Svc.Chat.Print("Cleared ?? old path files that were removed from the path library (file names are in dalamud.log).".Loc(deleted), "AutoDuty"));
            }
            catch (Exception ex)
            {
                Svc.Log.Warning($"Removed path cleanup failed; path downloads continue: {ex}");
            }
        }
    }
}
