using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;

namespace AutoDuty.Updater;

/// <summary>
/// 清掉「路線庫曾經派送、現在已刪」的本機路徑檔。純邏輯、不碰 Dalamud;記 log 與聊天提示由呼叫端做。
/// </summary>
/// <remarks>
/// 契約:現行清單（md5s.json）與已刪清單（removed_paths.json）要來自同一個來源的同一次更新。
/// 檔名比對一律不分大小寫:Windows 檔名不分大小寫,現行檔留著舊大小寫寫法時不能被當成已刪檔。
/// 只看路徑資料夾最上層:下載器只寫到最上層,子資料夾視為使用者自己整理的。
/// </remarks>
internal static class RemovedPathCleanup
{
    internal enum Kind
    {
        /// <summary>現行路線庫裡有（不分大小寫）,交給下載器。</summary>
        Current,
        /// <summary>路線庫已刪,本機改過也刪。</summary>
        Delete,
        /// <summary>路線庫已刪,但使用者列在「不更新的路徑檔」裡。</summary>
        ProtectedByUser,
        /// <summary>路線庫已刪,但正在跑的就是這個檔,下次更新再清。</summary>
        InUse,
        /// <summary>兩份清單都沒有＝使用者自建,不動。</summary>
        UserCreated,
    }

    internal readonly record struct Entry(string FileName, Kind Kind);

    internal sealed class Result
    {
        public List<Entry>                  Entries { get; } = [];
        public List<string>                 Deleted { get; } = [];
        public List<(string Name, string Error)> Failed { get; } = [];
        public bool                         Cancelled { get; set; }
    }

    internal static List<Entry> Classify(IEnumerable<string> localFileNames,
                                         IEnumerable<string> currentRepoNames,
                                         IEnumerable<string> removedRepoNames,
                                         IEnumerable<string> doNotUpdate,
                                         string? inUseFileName)
    {
        HashSet<string> current   = new(currentRepoNames, StringComparer.OrdinalIgnoreCase);
        HashSet<string> removed   = new(removedRepoNames.Where(n => !current.Contains(n)), StringComparer.OrdinalIgnoreCase);
        HashSet<string> protect   = new(doNotUpdate, StringComparer.OrdinalIgnoreCase);
        List<Entry>     entries   = [];

        foreach (string name in localFileNames)
        {
            Kind kind;
            if (current.Contains(name))
                kind = Kind.Current;
            else if (!removed.Contains(name))
                kind = Kind.UserCreated;
            else if (protect.Contains(name))
                kind = Kind.ProtectedByUser;
            else if (inUseFileName != null && string.Equals(name, inUseFileName, StringComparison.OrdinalIgnoreCase))
                kind = Kind.InUse;
            else
                kind = Kind.Delete;

            entries.Add(new Entry(name, kind));
        }

        return entries;
    }

    /// <summary>
    /// 分類並刪除。刪除集中在一個迴圈裡連續做完,資料夾監看的去抖動會把這些事件併成一次重掃。
    /// </summary>
    internal static Result Run(DirectoryInfo pathsDirectory,
                               IEnumerable<string> currentRepoNames,
                               IEnumerable<string> removedRepoNames,
                               IEnumerable<string> doNotUpdate,
                               string? inUseFileName,
                               Func<bool> cancelled)
    {
        Result result = new();

        IEnumerable<string> localNames = pathsDirectory.EnumerateFiles("*.json", SearchOption.TopDirectoryOnly)
                                                       .Select(f => f.Name)
                                                       .Where(n => n.EndsWith(".json", StringComparison.OrdinalIgnoreCase));

        result.Entries.AddRange(Classify(localNames, currentRepoNames, removedRepoNames, doNotUpdate, inUseFileName));

        foreach (Entry entry in result.Entries)
        {
            if (entry.Kind != Kind.Delete)
                continue;

            if (cancelled())
            {
                result.Cancelled = true;
                break;
            }

            try
            {
                File.Delete(Path.Combine(pathsDirectory.FullName, entry.FileName));
                result.Deleted.Add(entry.FileName);
            }
            catch (Exception ex)
            {
                result.Failed.Add((entry.FileName, ex.Message));
            }
        }

        return result;
    }
}
