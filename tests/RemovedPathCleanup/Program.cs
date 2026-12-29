using System.Runtime.CompilerServices;
using System.Text.Json;
using AutoDuty.Updater;
using K = AutoDuty.Updater.RemovedPathCleanup.Kind;

// 離線測：路線庫已刪的舊路徑檔清理（Patcher 更新時刪本機舊檔的分類與刪除）。
// 用法：dotnet run --project tests/RemovedPathCleanup
// 第二段用 repo 現行的 md5s.json 與 removed_paths.json，在暫存資料夾模擬使用者的 paths 資料夾。

int checks = 0;
void Check(bool condition, string message)
{
    checks++;
    if (!condition) throw new Exception(message);
}

K KindOf(List<RemovedPathCleanup.Entry> entries, string name) => entries.Single(e => e.FileName == name).Kind;

{
    var entries = RemovedPathCleanup.Classify(
        localFileNames:   ["(1) A.json", "(1) a old.json", "(2) mine.json", "(3) kept.json", "(4) running.json", "(5) B.json"],
        currentRepoNames: ["(1) A.json", "(5) b.json"],
        removedRepoNames: ["(1) A old.json", "(3) kept.json", "(4) running.json", "(5) B.json"],
        doNotUpdate:      ["(3) KEPT.json"],
        inUseFileName:    "(4) RUNNING.json");
    Check(KindOf(entries, "(1) A.json") == K.Current, "現行檔交給下載器");
    Check(KindOf(entries, "(1) a old.json") == K.Delete, "已刪檔不分大小寫比對 → 刪");
    Check(KindOf(entries, "(2) mine.json") == K.UserCreated, "兩份清單都沒有 → 使用者自建");
    Check(KindOf(entries, "(3) kept.json") == K.ProtectedByUser, "列在不更新清單 → 不刪（不分大小寫）");
    Check(KindOf(entries, "(4) running.json") == K.InUse, "正在跑的檔 → 這次不刪");
    Check(KindOf(entries, "(5) B.json") == K.Current, "已刪清單與現行檔只差大小寫 → 當現行檔，不刪");
}
{
    var entries = RemovedPathCleanup.Classify(["(1) x.json"], ["(9) y.json"], ["(1) x.json"], [], inUseFileName: null);
    Check(KindOf(entries, "(1) x.json") == K.Delete, "沒有正在跑的檔 → 照刪");
}

string repo = Path.GetFullPath(Path.Combine(Path.GetDirectoryName(SourcePath())!, "..", ".."));
string res = Path.Combine(repo, "AutoDuty", "Resources");
var md5s = JsonSerializer.Deserialize<Dictionary<string, string>>(File.ReadAllText(Path.Combine(res, "md5s.json")))!;
var removed = JsonSerializer.Deserialize<List<string>>(File.ReadAllText(Path.Combine(res, "removed_paths.json")))!;
Check(md5s.Count >= 250, $"md5s.json 筆數異常：{md5s.Count}");
Check(removed.Count > 0, "removed_paths.json 是空的");
Check(!removed.Any(r => md5s.Keys.Any(k => string.Equals(k, r, StringComparison.OrdinalIgnoreCase))), "已刪清單不可含現行檔名（不分大小寫）");

string w2w = "(1043) 「W2W-まとめ」 Castrum Meridianum.json";
string cuff = "(443) Alexander - the Cuff of the father.json";
string copy = "(445) Alexander - The Burden of the Father - Copy.json";
string mine = "(1036) 自建路線.json";
string protectedRemoved = "(1064) 「W2W-まとめ」 Sohm Al.json";
string[] current = ["(1043) Castrum Meridianum.json", "(1036) Sastasha.json"];

string tmp = Path.Combine(Path.GetTempPath(), "autoduty-removed-paths-" + Guid.NewGuid().ToString("N"));
Directory.CreateDirectory(Path.Combine(tmp, "sub"));
try
{
    foreach (string n in (string[])[w2w, cuff, copy, mine, protectedRemoved, .. current])
        File.WriteAllText(Path.Combine(tmp, n), "{\"edited\":true}");
    File.WriteAllText(Path.Combine(tmp, "sub", copy), "{}");

    var result = RemovedPathCleanup.Run(new DirectoryInfo(tmp), md5s.Keys, removed, [protectedRemoved], inUseFileName: null, cancelled: () => false);

    Check(!File.Exists(Path.Combine(tmp, w2w)), "W2W 舊路線（改過也一樣）要刪掉");
    Check(!File.Exists(Path.Combine(tmp, copy)), "- Copy 舊路線要刪掉");
    Check(File.Exists(Path.Combine(tmp, cuff)), "(443) 只差大小寫＝現行檔，不刪");
    Check(KindOf(result.Entries, cuff) == K.Current, "(443) 分類成現行檔");
    Check(File.Exists(Path.Combine(tmp, mine)) && KindOf(result.Entries, mine) == K.UserCreated, "使用者自建的不動");
    Check(File.Exists(Path.Combine(tmp, protectedRemoved)) && KindOf(result.Entries, protectedRemoved) == K.ProtectedByUser, "列在不更新清單的已刪檔不動");
    Check(current.All(n => File.Exists(Path.Combine(tmp, n))), "現行檔不動");
    Check(File.Exists(Path.Combine(tmp, "sub", copy)), "子資料夾不動");
    Check(result.Deleted.Count == 2 && result.Failed.Count == 0 && !result.Cancelled, $"刪 2 個、0 失敗：實際 {result.Deleted.Count}／{result.Failed.Count}");

    File.WriteAllText(Path.Combine(tmp, w2w), "{}");
    var cancelled = RemovedPathCleanup.Run(new DirectoryInfo(tmp), md5s.Keys, removed, [], inUseFileName: null, cancelled: () => true);
    Check(cancelled.Cancelled && cancelled.Deleted.Count == 0 && File.Exists(Path.Combine(tmp, w2w)), "卸載中 → 一個都不刪");

    Console.WriteLine($"模擬 paths 資料夾：刪 {string.Join("、", result.Deleted)}；留 {cuff}（現行檔的舊大小寫）");
}
finally
{
    Directory.Delete(tmp, recursive: true);
}

Console.WriteLine($"OK：{checks} 項檢查通過");

static string SourcePath([CallerFilePath] string path = "") => path;
