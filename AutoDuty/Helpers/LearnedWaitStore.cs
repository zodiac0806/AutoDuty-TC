using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Runtime.CompilerServices;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using ECommons.DalamudServices;

namespace AutoDuty.Helpers
{
    /// <summary>
    /// 一筆學到的等待時間。步驟身分＝路線檔名＋步驟名稱＋座標＋路線檔裡原本的第一個參數＋同身分中的第幾個（1 起算）。
    /// <see cref="Count"/> 是記下當時同身分的步驟總數；載入時總數不同＝路線改過、對不準，整筆捨棄。
    /// </summary>
    internal sealed class LearnedWait
    {
        [JsonPropertyName("file")]     public string File     { get; set; } = string.Empty;
        [JsonPropertyName("name")]     public string Name     { get; set; } = string.Empty;
        [JsonPropertyName("x")]        public float  X        { get; set; }
        [JsonPropertyName("y")]        public float  Y        { get; set; }
        [JsonPropertyName("z")]        public float  Z        { get; set; }
        [JsonPropertyName("original")] public string Original { get; set; } = string.Empty;
        [JsonPropertyName("ordinal")]  public int    Ordinal  { get; set; }
        [JsonPropertyName("count")]    public int    Count    { get; set; }
        [JsonPropertyName("value")]    public string Value    { get; set; } = string.Empty;
    }

    internal enum LearnedWaitOutcome { Applied, AlreadyInFile, Mismatch }

    internal sealed class LearnedWaitResolution
    {
        public LearnedWait        Entry   { get; init; } = null!;
        public LearnedWaitOutcome Outcome { get; init; }
        public int                Index   { get; init; } = -1;
    }

    /// <summary>
    /// 跳過等待時學到的等待時間，另存在設定目錄的 <see cref="StoreFileName"/>，載入路線時疊上去。
    /// 路線檔本身不改：改了雜湊就對不上更新清單，下次啟動整份被重新下載蓋掉（學到的也跟著消失）。
    /// </summary>
    internal sealed class LearnedWaitStore
    {
        internal const string StoreFileName = "LearnedWaitTimes.json";

        private sealed class StoreFile
        {
            [JsonPropertyName("entries")] public List<LearnedWait> Entries { get; set; } = [];
        }

        private static readonly JsonSerializerOptions JsonOptions = new() { WriteIndented = true };

        /// <summary>被疊上學到值的步驟 → 路線檔裡原本的第一個參數。身分比對一律用原值，學到的值不算身分。</summary>
        private static readonly ConditionalWeakTable<PathAction, string> Originals = new();

        private static readonly Lazy<LearnedWaitStore> SharedLazy = new(() => new LearnedWaitStore(
            Path.Combine(Svc.PluginInterface.ConfigDirectory.FullName, StoreFileName),
            msg => Svc.Log.Information(msg),
            msg => Svc.Chat.Print(msg, "AutoDuty")));

        internal static LearnedWaitStore Shared => SharedLazy.Value;

        private readonly string         _path;
        private readonly Action<string> _log;
        private readonly Action<string> _chat;
        private readonly object         _gate = new();
        private List<LearnedWait>?      _entries;
        private bool                    _unreadInPlace;

        internal LearnedWaitStore(string path, Action<string> log, Action<string> chat)
        {
            _path = path;
            _log  = log;
            _chat = chat;
        }

        internal static string? OriginalArg0(PathAction a) =>
            Originals.TryGetValue(a, out string? original) ? original : a.Arguments.Count > 0 ? a.Arguments[0] : null;

        /// <summary>把學到的值寫進記憶體裡的步驟，第一次改時記下原值。</summary>
        internal static void SetLearned(PathAction a, string value)
        {
            if (a.Arguments.Count == 0)
                return;

            Originals.GetValue(a, k => k.Arguments[0]);
            a.Arguments[0] = value;
        }

        private static bool SameIdentity(PathAction a, string name, float x, float y, float z, string? arg0) =>
            a.Name.Equals(name, StringComparison.OrdinalIgnoreCase) &&
            a.Position.X == x && a.Position.Y == y && a.Position.Z == z &&
            arg0 != null && OriginalArg0(a) == arg0;

        /// <summary>符合 <paramref name="same"/> 的步驟共幾個，以及第 <paramref name="index"/> 步是其中第幾個（1 起算；取 index 以前最後一個符合的序位）。</summary>
        internal static (int Ordinal, int Count) OrdinalOf(IReadOnlyList<PathAction> steps, int index, Func<PathAction, bool> same)
        {
            int ordinal = 0, count = 0;
            for (int i = 0; i < steps.Count; i++)
            {
                if (!same(steps[i]))
                    continue;
                count++;
                if (i <= index)
                    ordinal = count;
            }
            return (ordinal, count);
        }

        /// <summary>符合 <paramref name="same"/> 的步驟共幾個，以及其中第 <paramref name="ordinal"/> 個（1 起算）在第幾步；沒有＝-1。</summary>
        internal static (int Count, int Index) FindNth(IReadOnlyList<PathAction> steps, int ordinal, Func<PathAction, bool> same)
        {
            int count = 0, nth = -1;
            for (int i = 0; i < steps.Count; i++)
            {
                if (!same(steps[i]))
                    continue;
                count++;
                if (count == ordinal)
                    nth = i;
            }
            return (count, nth);
        }

        /// <summary>從路線檔（未疊學到值）的第 <paramref name="index"/> 步建一筆紀錄；該步沒有參數回 null。</summary>
        internal static LearnedWait? BuildEntry(string fileName, IReadOnlyList<PathAction> disk, int index, string value)
        {
            if (index < 0 || index >= disk.Count || OriginalArg0(disk[index]) is not { } original)
                return null;

            PathAction step = disk[index];
            (int ordinal, int count) = OrdinalOf(disk, index, a => SameIdentity(a, step.Name, step.Position.X, step.Position.Y, step.Position.Z, original));

            return new LearnedWait
            {
                File = fileName, Name = step.Name, X = step.Position.X, Y = step.Position.Y, Z = step.Position.Z,
                Original = original, Ordinal = ordinal, Count = count, Value = value,
            };
        }

        /// <summary>純判斷：每筆紀錄在這份步驟清單裡對到哪一步。不改清單。</summary>
        internal static List<LearnedWaitResolution> Resolve(IReadOnlyList<PathAction> actions, IEnumerable<LearnedWait> entries)
        {
            List<LearnedWaitResolution> result = [];
            foreach (LearnedWait e in entries)
            {
                (int count, int nth) = FindNth(actions, e.Ordinal, a => SameIdentity(a, e.Name, e.X, e.Y, e.Z, e.Original));

                if (count == e.Count && nth >= 0)
                {
                    result.Add(new LearnedWaitResolution { Entry = e, Outcome = LearnedWaitOutcome.Applied, Index = nth });
                    continue;
                }

                // 路線檔本身已經是學到的值（建置分頁存過、或上游剛好改成同值）：不必再疊，紀錄可以收掉。
                bool inFile = actions.Any(a => SameIdentity(a, e.Name, e.X, e.Y, e.Z, e.Value));
                result.Add(new LearnedWaitResolution { Entry = e, Outcome = inFile ? LearnedWaitOutcome.AlreadyInFile : LearnedWaitOutcome.Mismatch });
            }
            return result;
        }

        private static bool SameKey(LearnedWait a, LearnedWait b) =>
            a.File.Equals(b.File, StringComparison.OrdinalIgnoreCase) && a.Name.Equals(b.Name, StringComparison.OrdinalIgnoreCase) &&
            a.X == b.X && a.Y == b.Y && a.Z == b.Z && a.Original == b.Original && a.Ordinal == b.Ordinal;

        internal int EntryCount
        {
            get { lock (_gate) return EnsureLoaded().Count; }
        }

        /// <summary>記下（或更新）一筆並立即存檔。</summary>
        internal void Remember(LearnedWait entry)
        {
            lock (_gate)
            {
                List<LearnedWait> entries = EnsureLoaded();
                entries.RemoveAll(e => SameKey(e, entry));
                entries.Add(entry);
                Save(entries);
            }
        }

        /// <summary>把屬於 <paramref name="fileName"/> 的紀錄疊到剛從路線檔讀出的步驟上；對不上的整筆捨棄並在聊天欄說明。回傳套用筆數。</summary>
        internal int ApplyTo(string fileName, List<PathAction> actions)
        {
            List<LearnedWaitResolution> resolved;
            lock (_gate)
            {
                List<LearnedWait> entries = EnsureLoaded();
                List<LearnedWait> mine = entries.Where(e => e.File.Equals(fileName, StringComparison.OrdinalIgnoreCase)).ToList();
                if (mine.Count == 0)
                    return 0;

                resolved = Resolve(actions, mine);
                int removed = entries.RemoveAll(e => resolved.Any(r => r.Outcome != LearnedWaitOutcome.Applied && ReferenceEquals(r.Entry, e)));
                if (removed > 0)
                    Save(entries);
            }

            List<string> applied = [];
            foreach (LearnedWaitResolution r in resolved)
            {
                LearnedWait e = r.Entry;
                switch (r.Outcome)
                {
                    case LearnedWaitOutcome.Applied:
                        SetLearned(actions[r.Index], e.Value);
                        applied.Add($"第 {r.Index} 步 {e.Name} {Seconds(e.Original)}→{Seconds(e.Value)} 秒");
                        break;
                    case LearnedWaitOutcome.AlreadyInFile:
                        _log($"[學到的等待] 路線「{fileName}」的 {e.Name} 已經是 {Seconds(e.Value)} 秒，移除這筆紀錄");
                        break;
                    default:
                        _log($"[學到的等待] 路線「{fileName}」找不到對應步驟（{e.Name} 原 {Seconds(e.Original)} 秒、第 {e.Ordinal}/{e.Count} 個），捨棄學到的 {Seconds(e.Value)} 秒");
                        _chat($"路線「{fileName}」更新後找不到之前跳過等待學到的步驟（{e.Name}，原 {Seconds(e.Original)} 秒→{Seconds(e.Value)} 秒），已捨棄這筆，這一步改照路線檔等待");
                        break;
                }
            }

            if (applied.Count > 0)
                _log($"[學到的等待] 路線「{fileName}」套用 {applied.Count} 筆學到的等待時間：{string.Join("；", applied)}");

            return applied.Count;
        }

        /// <summary>載入路線時呼叫；任何例外只記 log，不讓路線因此載入失敗。</summary>
        internal static void ApplyShared(string fileName, List<PathAction> actions)
        {
            try
            {
                Shared.ApplyTo(fileName, actions);
            }
            catch (Exception ex)
            {
                Svc.Log.Information($"[學到的等待] 套用到路線「{fileName}」時發生例外，這次照路線檔等待：{ex}");
            }
        }

        internal static string Seconds(string ms) =>
            int.TryParse(ms, NumberStyles.Integer, CultureInfo.InvariantCulture, out int v) ? (v / 1000f).ToString("0.0", CultureInfo.InvariantCulture) : ms;

        private List<LearnedWait> EnsureLoaded()
        {
            if (_entries != null)
                return _entries;

            _entries = [];
            if (!File.Exists(_path))
                return _entries;

            try
            {
                string json = File.ReadAllText(_path, Encoding.UTF8);
                _entries = JsonSerializer.Deserialize<StoreFile>(json, JsonOptions)?.Entries ?? [];
            }
            catch (Exception ex)
            {
                // 讀不了的檔移到旁邊保留，不在原處覆寫掉。
                string aside = _path + ".bad";
                string result = $"原檔移到 {Path.GetFileName(aside)}";
                try { File.Move(_path, aside, true); }
                catch (Exception moveEx)
                {
                    _unreadInPlace = true;
                    result = $"原檔搬不開（{moveEx.Message}），存檔前會再試一次，搬不開就不覆寫";
                }
                _log($"[學到的等待] 讀不了 {StoreFileName}，改從空白開始，{result}：{ex.Message}");
            }
            return _entries;
        }

        private void Save(List<LearnedWait> entries)
        {
            // 還留在原處、沒讀進來的原檔先搬開；搬不開就讓例外出去，這次不寫。
            if (_unreadInPlace)
            {
                if (File.Exists(_path))
                    File.Move(_path, _path + ".bad", true);
                _unreadInPlace = false;
            }

            string json = JsonSerializer.Serialize(new StoreFile { Entries = entries }, JsonOptions);
            string temp = _path + ".tmp";
            File.WriteAllText(temp, json, new UTF8Encoding(false));
            File.Move(temp, _path, true);
        }
    }
}
