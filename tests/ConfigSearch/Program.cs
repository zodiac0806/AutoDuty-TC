using System.Text;
using System.Text.RegularExpressions;
using AutoDuty.Windows;

// 離線測：比對規則、區段計數，以及關鍵字表和 ConfigTab 原始碼／繁中 ini 有沒有對上。
// 用法：dotnet run --project tests/ConfigSearch（從任何工作目錄都可，往上找 AutoDuty.sln 定位 repo）。

int checks = 0;
void Check(bool condition, string message)
{
    checks++;
    if (!condition) throw new Exception(message);
}

var root = AppContext.BaseDirectory;
while (!File.Exists(Path.Combine(root, "AutoDuty.sln")))
    root = Path.GetDirectoryName(root.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar))
           ?? throw new Exception("AutoDuty.sln not found above " + AppContext.BaseDirectory);
string Read(string rel) => File.ReadAllText(Path.Combine(root, rel), Encoding.UTF8).Replace("\r\n", "\n");

// ── 比對規則（與 ICE 同一份）
Check(SettingsSearchMatch.Terms("  \u3000 ").Length == 0, "whitespace-only (incl. ideographic space) means no search");
Check(SettingsSearchMatch.Terms("修理\u3000自動").SequenceEqual(new[] { "修理", "自動" }), "split on ideographic space");
Check(SettingsSearchMatch.Matches(SettingsSearchMatch.Terms("REPAIR"), "Auto Repair"), "case-insensitive");
Check(!SettingsSearchMatch.Matches(SettingsSearchMatch.Terms("修理 坐騎"), "自動修理"), "every term must match");
Check(ConfigSearchIndex.StripImGuiId("等待上限（秒）##X") == "等待上限（秒）", "strip ImGui id");

// ── 同 ECommons Localization.Init 的讀法
var loc = new Dictionary<string, string>(StringComparer.Ordinal);
foreach (var raw in Read("AutoDuty/LanguageChineseTraditional.ini").Split('\n'))
{
    var line = raw.Replace("\\n", "\n");
    if (string.IsNullOrWhiteSpace(line)) continue;
    var e = line.Split("==");
    if (e.Length == 2) loc[e[0]] = e[1];
}
string Loc(string s) => loc.TryGetValue(s, out var v) && !string.IsNullOrEmpty(v) ? v : s;

var index = ConfigSearchIndex.Build(ConfigSearchTable.Sections, Loc);

// ── 表裡每個字串都要逐字出現在 ConfigTab 原始碼（串接的字面值先併起來）
var source = Read("AutoDuty/Windows/ConfigTab.cs") + "\n" + Read("AutoDuty/Windows/ConfigTab.Multibox.cs");
var joined = Regex.Replace(source, "\"\\s*\\+\\s*\"", "");
string ToLiteral(string s) => "\"" + s.Replace("\\", "\\\\").Replace("\"", "\\\"").Replace("\n", "\\n") + "\"";
var tableStrings = new HashSet<string>(StringComparer.Ordinal);
foreach (var s in ConfigSearchTable.Sections)
{
    Check(joined.Contains(ToLiteral(s.Title)), $"section title not in source: {s.Title}");
    // 開發者區段原本就不翻譯（只有開發版看得到）。
    Check(s.Id == ConfigSearchSection.Dev || loc.ContainsKey(s.Title), $"section title has no translation: {s.Title}");
    foreach (var item in s.Items)
        foreach (var part in item)
        {
            Check(joined.Contains(ToLiteral(part)), $"table string not in ConfigTab source (label changed?): {part}");
            tableStrings.Add(part);
        }
}

// ── 反方向：ConfigTab 每個勾選框都要在表裡（新增勾選框忘了補表＝搜不到）
string Unescape(string lit)
{
    Check(!Regex.IsMatch(lit, @"\\[^n""\\]"), $"unexpected escape in {lit}");
    return lit.Replace("\\n", "\n").Replace("\\\"", "\"").Replace("\\\\", "\\");
}
var checkboxes = Regex.Matches(source, "ImGui\\.Checkbox\\(\\s*\"((?:[^\"\\\\]|\\\\.)*)\"").Select(m => Unescape(m.Groups[1].Value)).ToList();
Check(checkboxes.Count >= 70, $"checkbox scan looks broken: only {checkboxes.Count}");
foreach (var cb in checkboxes)
    Check(tableStrings.Contains(cb), $"checkbox missing from ConfigSearchTable: {cb}");

// ── 搜尋框自己的字串都有譯文
var searchSrc = Read("AutoDuty/Windows/ConfigTab.Search.cs");
var searchKeys = Regex.Matches(searchSrc, "\\(((?:\"(?:[^\"\\\\]|\\\\.)*\"\\s*\\+?\\s*)+)\\)\\.Loc\\(|(\"(?:[^\"\\\\]|\\\\.)*\")\\.Loc\\(")
    .Select(m => m.Groups[1].Success ? m.Groups[1].Value : m.Groups[2].Value)
    .Select(v => Unescape(Regex.Replace(v.Trim(), "\"\\s*\\+\\s*\"", "").Trim('"')))
    .ToList();
Check(searchKeys.Count == 5, $"expected 5 Loc keys in ConfigTab.Search.cs, got {searchKeys.Count}");
foreach (var k in searchKeys)
    Check(loc.ContainsKey(k), $"search UI string has no translation: {k}");

// ── 實際查詢
var hits = new int[ConfigSearchIndex.SectionCount];
string Report(string q)
{
    var total = index.Count(SettingsSearchMatch.Terms(q), hits);
    var parts = Enumerable.Range(0, hits.Length).Where(i => hits[i] > 0).Select(i => $"{(ConfigSearchSection)i}={hits[i]}");
    var line = $"{q}: total={total} [{string.Join(", ", parts)}]";
    Console.WriteLine(line);
    return line;
}
int Hit(ConfigSearchSection s) => hits[(int)s];

Report("修理");
Check(Hit(ConfigSearchSection.PreLoop) > 0 && Hit(ConfigSearchSection.Overlay) > 0, "修理 should hit Pre-Loop (Auto Repair) and Overlay (Repair button)");
Check(Hit(ConfigSearchSection.BetweenLoop) == 0, "修理 has no option in Between Loop");

Report("repair");
Check(Hit(ConfigSearchSection.PreLoop) > 0, "English source text is searchable");

Report("自動修理");
Check(Hit(ConfigSearchSection.PreLoop) == 1 && Hit(ConfigSearchSection.Overlay) == 0, "自動修理 only the Auto Repair option");

Report("傳喚鈴");
Report("精製");
Report("坦克");
Check(Hit(ConfigSearchSection.DutyConfig) >= Hit(ConfigSearchSection.Bmai) + Hit(ConfigSearchSection.Wrath) + Hit(ConfigSearchSection.W2W) + Hit(ConfigSearchSection.Advanced),
      "parent count includes children");
Report("號令 坦克");
Check(Hit(ConfigSearchSection.DutyConfig) > 0, "multi-term AND within one option (hard-coded Chinese help)");
Report("W2W");
Check(Hit(ConfigSearchSection.W2W) > 0, "title argument is searchable");
Report("輪間設定");
Check(Hit(ConfigSearchSection.BetweenLoop) == ConfigSearchTable.Sections.Single(s => s.Id == ConfigSearchSection.BetweenLoop).Items.Length,
      "section title match shows every option in it");
Report("zzzz不存在");
Check(hits.All(h => h == 0), "no match anywhere");
Check(index.Count([], hits) == 0 && hits.All(h => h == 0), "no terms = no counts");

Console.WriteLine($"ConfigSearch: {checks} checks passed");
