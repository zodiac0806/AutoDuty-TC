using ECommons;
using FFXIVClientStructs.FFXIV.Client.Game;
using Serilog.Events;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Numerics;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace AutoDuty.Data
{
    using Lumina.Excel.Sheets;

    public class Classes
    {
        public class LogMessage
        {
            public string Message { get; set; } = string.Empty;
            public LogEventLevel LogEventLevel { get; set; }
        }

        public class Content
        {
            public uint              RowId                  { get; set; }
            public uint              Id                     { get; set; }
            public string?           Name                   { get; set; }
            public string?           EnglishName            { get; set; }
            public uint              TerritoryType          { get; set; }
            public uint              ExVersion              { get; set; }
            public byte              ClassJobLevelRequired  { get; set; }
            public uint              ItemLevelRequired      { get; set; }
            public uint              DawnRowId              { get; set; }
            public int               DawnIndex              { get; set; } = -1;
            public ushort            DawnIndicator          { get; set; }
            public uint              ContentFinderCondition { get; set; }
            public uint              ContentType            { get; set; }
            public uint              ContentMemberType      { get; set; }
            public int               TrustIndex             { get; set; } = -1;
            public bool              VariantContent         { get; set; } = false;
            public int               VVDIndex               { get; set; } = -1;
            public bool              GCArmyContent          { get; set; } = false;
            public int               GCArmyIndex            { get; set; } = -1;
            public List<TrustMember> TrustMembers           { get; set; } = [];
            public DutyMode          DutyModes              { get; set; } = DutyMode.None;
            public uint              UnlockQuest            { get; init; }
        }

        public class RunContext
        {
            public RunSource Source { get; init; } = RunSource.Manual;
            public Content   Duty   { get; init; } = null!;

            public int PathIndex { get; init; } = -1;

            /// <summary>
            /// Optional loop override for this run. When 0 or less, run uses current effective loop logic.
            /// </summary>
            public int Loops { get; init; } = 0;

            public bool StartFromZero { get; init; } = true;
            public bool BareMode      { get; init; } = false;

            /// <summary>
            /// Planner item index at the time this context was built (or -1 when not a planner run).
            /// </summary>
            public int PlannerItemIndex { get; init; } = -1;

            /// <summary>
            /// When true, a positive <see cref="Loops"/> value should be persisted back to config LoopTimes.
            /// Preserves the legacy behavior of Run(territoryType, loops).
            /// </summary>
            public bool PersistLoopsToConfig { get; init; } = false;
        }

        public class TrustMember
        {
            public byte Index { get; set; }
            public TrustRole Role { get; set; } // 0 = DPS, 1 = Healer, 2 = Tank, 3 = G'raha All Rounder
            public ClassJob? Job { get; set; } = null;//closest actual job that applies. G'raha gets Blackmage
            public string Name { get; set; } = string.Empty;
            public TrustMemberName MemberName { get; set; }

            public uint Level { get; set; }
            public uint LevelCap { get; set; }
            public uint LevelInit { get; set; }
            public bool LevelIsSet { get; set; }
            public uint UnlockQuest { get; init; }

            public bool Available => this.UnlockQuest <= 0 || QuestManager.IsQuestComplete(this.UnlockQuest);

            public void ResetLevel()
            {
                Level      = LevelInit;
                LevelIsSet = LevelInit == LevelCap;
            }

            public void SetLevel(uint level)
            {
                if (level >= LevelInit-1)
                {
                    LevelIsSet = true;
                    Level = level;
                }
            }
        }

        public class PathFile
        {
            [JsonPropertyName("actions")]
            public List<PathAction> Actions { get; set; } = [];

            [JsonPropertyName("meta")]
            public PathFileMetaData Meta { get; set; } = new()
            {
                CreatedAt = Plugin.Version,
                Changelog = [],
                Notes = []
            };

            /// <summary>
            /// 路線檔的唯一讀入點。回傳值與 <see cref="Actions"/> 保證不是 null;內容是 null 或沒有步驟清單時擲
            /// <see cref="JsonException"/>,與其他解析失敗走同一條路。
            /// </summary>
            public static PathFile Parse(string json) =>
                JsonSerializer.Deserialize<PathFile>(json, global::AutoDuty.Windows.BuildTab.jsonSerializerOptions) is { Actions: not null } file
                    ? file
                    : throw new JsonException("path file has no action list");
        }

        public class PathAction
        {
            [JsonConverter(typeof(JsonStringEnumConverter))]
            [JsonPropertyName("tag")]
            public ActionTag Tag { get; set; } = ActionTag.None;

            [JsonPropertyName("name")]
            public string Name { get; set; } = string.Empty;

            [JsonPropertyName("position")]
            public Vector3 Position { get; set; } = Vector3.Zero;

            [JsonPropertyName("arguments")]
            public List<string> Arguments { get; set; } = [];

            /// <summary>
            /// 這個步驟的執行條件。空集合＝無條件執行(與加入本欄位之前的行為完全相同)。
            /// 全部成立才執行,任何一個不成立就整步跳過。
            /// </summary>
            [JsonPropertyName("conditions")]
            public List<PathActionCondition> Conditions { get; set; } = [];

            /// <summary>
            /// 移動途中的持續條件。空集合＝不檢查。任何一個不成立就中止這一步、直接往下一步。
            /// 少了這個欄位,上游路徑檔裡的條件會被 System.Text.Json 靜默丟掉。
            /// </summary>
            [JsonPropertyName("conditionsWhile")]
            public List<PathActionCondition> ConditionsWhile { get; set; } = [];

            /// <summary>
            /// 離開條件。空集合＝照舊做完就往下。不成立時不推進,從頭重做這一步,直到全部成立
            /// （或達到 <see cref="UntilMaxRedo"/>）。
            /// </summary>
            [JsonPropertyName("conditionsUntil")]
            public List<PathActionCondition> ConditionsUntil { get; set; } = [];

            /// <summary>
            /// 離開條件不成立時最多重做幾次;超過就停下並標「需要幫忙」,不往下走。0＝不限(加入本欄位之前的行為)。
            /// </summary>
            /// <remarks>本 fork 自有欄位,上游沒有;值為 0 時不寫出,建置分頁存檔不會讓其他路徑檔多出這個鍵。</remarks>
            [JsonPropertyName("untilMaxRedo")]
            [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
            public int UntilMaxRedo { get; set; }

            /// <summary>
            /// 站在這一步的定點等待（Wait 計時中）時，暫時請 BossMod AI 不要自動移動與閃避；血量不足時不壓制。false＝既有行為。
            /// </summary>
            /// <remarks>本 fork 自有欄位;刻意不做成 <see cref="Flags"/> 的新列舉值:舊版插件讀到不認得的列舉字串會整份路徑讀取失敗,未知的布林鍵則只會被忽略。</remarks>
            [JsonPropertyName("holdPosition")]
            [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
            public bool HoldPosition { get; set; }

            [JsonPropertyName("note")]
            public string Note { get; set; } = string.Empty;

            /// <summary>
            /// 這個步驟的旗標。預設 <see cref="PathActionFlags.None"/>(＝加入本欄位之前的行為)。
            /// 上游把原本寫在 <see cref="Note"/> 裡的 <c>!TankClose</c> 慣例換成了這個欄位,
            /// 所以少了它,取回上游路徑檔時整個標記會被靜默丟掉(System.Text.Json 預設忽略未對應成員)。
            /// </summary>
            [JsonConverter(typeof(JsonStringEnumConverter))]
            [JsonPropertyName("flags")]
            public PathActionFlags Flags { get; set; } = PathActionFlags.None;

            /// <summary>深複本：用存路線檔的同一套序列化往返，條件（多型）與所有清單都是新物件。</summary>
            /// <remarks>不用 ECommons <c>JSONClone</c>：那是 Newtonsoft，不認本型別的 STJ 屬性，抽象條件型別也建不出來。</remarks>
            public PathAction DeepClone(JsonSerializerOptions options) =>
                JsonSerializer.Deserialize<PathAction>(JsonSerializer.Serialize(this, options), options)
                ?? throw new JsonException("PathAction 往返序列化得到 null");
        }

        public class PathFileMetaData
        {
            [JsonPropertyName("createdAt")]
            public int CreatedAt { get; set; }

            [JsonPropertyName("changelog")]
            public List<PathFileChangelogEntry> Changelog { get; set; } = [];

            public int LastUpdatedVersion => Changelog.Count > 0 ? Changelog.Last().Version : CreatedAt;

            [JsonPropertyName("notes")]
            public List<string> Notes { get; set; } = [];
        }

        public class PathFileChangelogEntry
        {
            [JsonPropertyName("version")]
            public int Version { get; set; }

            [JsonPropertyName("change")]
            public string Change { get; set; } = string.Empty;
        }

        public class PollResponseClass
        {
            [JsonPropertyName("interval")]
            public int Interval { get; set; } = -1;

            [JsonPropertyName("error")]
            public string Error { get; set; } = string.Empty;

            [JsonPropertyName("error_description")]
            public string Error_Description { get; set; } = string.Empty;

            [JsonPropertyName("error_uri")]
            public string Error_Uri { get; set; } = string.Empty;

            [JsonPropertyName("access_token")]
            public string Access_Token = string.Empty;

            [JsonPropertyName("expires_in")]
            public int Expires_In { get; set; } = 0;

            [JsonPropertyName("refresh_token")]
            public string Refresh_Token = string.Empty;

            [JsonPropertyName("refresh_token_expires_in")]
            public int Refresh_Token_Expires_In = 0;

            [JsonPropertyName("token_type")]
            public string Token_Type = string.Empty;

            [JsonPropertyName("scope")]
            public string Scope = string.Empty;
        }

        public class UserCode
        {
            [JsonPropertyName("device_code")]
            public string Device_Code { get; set; } = string.Empty;

            [JsonPropertyName("expires_in")]
            public int Expires_In { get; set; } = 0;

            [JsonPropertyName("user_code")]
            public string User_Code { get; set; } = string.Empty;

            [JsonPropertyName("verification_uri")]
            public string Verification_Uri { get; set; } = string.Empty;

            [JsonPropertyName("interval")]
            public int Interval { get; set; } = 500;
        }

        public class GitHubIssue
        {
            [JsonPropertyName("title")]
            public string Title { get; set; } = "[Bug] ";

            [JsonPropertyName("body")]
            public string Body { get; set; } = string.Empty;

            [JsonPropertyName("labels")]
            public List<string> Labels = ["bug", "unconfirmed"];

            public static string Version => $"{Plugin.Version}";

            public static string LogFile => Plugin.DalamudLogEntries.SelectMulti(x => x.Message).ToList().ToCustomString("\n");

            public static string InstalledPlugins => PluginInterface.InstalledPlugins.Select(x => $"{x.InternalName}, Version= {x.Version}").ToList().ToCustomString("\n");

            public static string ConfigFile => ReadConfigFile().ToCustomString("\n");

            private static List<string> ReadConfigFile()
            {
                using FileStream fs = new(Plugin.ConfigFile.FullName, FileMode.Open, FileAccess.Read, FileShare.ReadWrite);
                using StreamReader sr = new(fs);
                string? x;
                List<string> strings = [];
                while ((x = sr.ReadLine()) != null)
                {
                    strings.Add(x);
                }
                return strings;
            }
        }
    }
}
