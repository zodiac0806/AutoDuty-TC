using ECommons;
using ECommons.DalamudServices;
using System.Collections.Generic;
using System.Linq;
using ECommons.GameFunctions;
using ECommons.LanguageHelpers;
using FFXIVClientStructs.FFXIV.Client.Game.UI;
using Lumina.Data;

namespace AutoDuty.Helpers
{
    using static Data.Classes;
    using Dalamud.Utility;
    using Lumina.Excel.Sheets;

    internal static class ContentHelper
    {
        internal static Dictionary<uint, Content> DictionaryContent { get; set; } = [];

        /// <summary>現行資料片＝ExVersion 表最大列號；只讀一次並快取，讀不到退回 <see cref="CurrentExpansion.Fallback"/>。</summary>
        internal static uint CurrentExVersion => CurrentExVersionLazy.Value;

        private static readonly System.Lazy<uint> CurrentExVersionLazy = new(ReadCurrentExVersion);

        private static uint ReadCurrentExVersion()
        {
            uint? max = null;
            string reason = "表是空的";
            try
            {
                max = CurrentExpansion.MaxRowId(Svc.Data.GetExcelSheet<Lumina.Excel.Sheets.ExVersion>().Select(row => row.RowId));
            }
            catch (System.Exception ex)
            {
                reason = ex.Message;
            }

            if (max is { } value)
                return value;

            Svc.Log.Information($"[ContentHelper] ExVersion 表讀不到（{reason}），現行資料片退回 {CurrentExpansion.Fallback}");
            return CurrentExpansion.Fallback;
        }

        // 契約：索引＝GcArmyCapture 視窗的選項格（callback 11 直接送出），順序＝視窗順序（依等級），不可插入或附加在尾端。
        private static List<uint> ListGCArmyContent { get; set; } = [1245, 1039, 1041, 1042, 171, 172, 159, 160, 349, 362, 188, 1064, 1066, 430, 510];
        
        private static List<uint> ListVVDContent { get; set; } = [1069, 1137, 1176]; //[1069, 1075, 1076, 1137, 1155, 1156, 1176, 1179, 1180]; *Criterions

        private static bool TryGetDawnIndex(uint indexIn, uint ex, out int indexOut)
        {
            indexOut = -1;
            if (indexIn < 1) return false;
            indexOut = DawnIndex(indexIn, ex);
            return true;
        }

        private static int DawnIndex(uint index, uint ex)
        {
            return ex switch
            {
                0 => (int)index - 200,
                1 => (int)index - 215,
                2 => (int)index - 224,
                3 => (int)index - 1,
                4 => (int)index - 12,
                5 => (int)index - 24,
                _ => -1
            };
        }

        private static bool TryGetTrustIndex(int indexIn, uint ex, out int indexOut)
        {
            indexOut = -1;
            if (indexIn < 0) return false;
            indexOut = TrustIndex(indexIn, ex);
            return true;
        }

        private static int TrustIndex(int index, uint ex)
        {
            return ex switch
            {
                3 => index,
                4 => index - 11,
                5 => index - 22,
                _ => -1
            };
        }

        internal static void PopulateDuties()
        {
            var listContentFinderCondition     = Svc.Data.GameData.GetExcelSheet<ContentFinderCondition>();
            var contentFinderConditionsEnglish = Svc.Data.GameData.GetExcelSheet<ContentFinderCondition>(Language.English);

            var listDawnContent = Svc.Data.GameData.GetExcelSheet<DawnContent>();

            var listDawnParticipableContent = Svc.Data.GameData.GetSubrowExcelSheet<DawnContentParticipable>();


            if (listContentFinderCondition == null || listDawnContent == null || listDawnParticipableContent == null) return;

            foreach (var contentFinderCondition in listContentFinderCondition)
            {
                if (contentFinderCondition.ContentType.ValueNullable == null || contentFinderCondition.TerritoryType.ValueNullable?.ExVersion.ValueNullable == null || (contentFinderCondition.ContentType.Value.RowId != 2 && contentFinderCondition.ContentType.Value.RowId != 4 && contentFinderCondition.ContentType.Value.RowId != 5 && contentFinderCondition.ContentType.Value.RowId != 30) || contentFinderCondition.Name.ToString().IsNullOrEmpty())
                    continue;

                static string CleanName(string name)
                {
                    string result = char.ToUpper(name.First()) + name.Substring(1);
                    return result;
                }
                
                DawnContent?           dawnContent      = listDawnContent.FirstOrDefault(x => x.Content.ValueNullable?.RowId == contentFinderCondition.RowId);
                ContentFinderCondition englishCondition = contentFinderConditionsEnglish?.GetRow(contentFinderCondition.RowId) ?? contentFinderCondition;

                var content = new Content
                              {
                                  UnlockQuest = dawnContent?.RowId != default(uint) ? dawnContent?.Unknown0 ?? 0 : 0
                              };
                content.Id                     = contentFinderCondition.Content.RowId;
                content.RowId                  = contentFinderCondition.RowId;
                content.Name                   = CleanName(contentFinderCondition.Name.ToDalamudString().TextValue);
                content.EnglishName            = CleanName(englishCondition!.Name.ToDalamudString().TextValue);
                content.TerritoryType          = contentFinderCondition.TerritoryType.Value.RowId;
                content.ContentType            = contentFinderCondition.ContentType.Value.RowId;
                content.ContentMemberType      = contentFinderCondition.ContentMemberType.ValueNullable?.RowId ?? 0;
                content.ContentFinderCondition = contentFinderCondition.RowId;
                content.ExVersion              = contentFinderCondition.TerritoryType.Value.ExVersion.Value.RowId;
                content.ClassJobLevelRequired  = contentFinderCondition.ClassJobLevelRequired;
                content.ItemLevelRequired      = contentFinderCondition.ItemLevelRequired;
                content.DawnRowId              = dawnContent?.RowId ?? 0;
                content.DawnIndex              = TryGetDawnIndex(dawnContent?.RowId ?? 0, contentFinderCondition.TerritoryType.Value.ExVersion.Value.RowId, out int dawnIndex) ? dawnIndex : -1;
                content.DawnIndicator          = (ushort) (dawnContent?.RowId != default(uint) ? dawnContent?.Unknown15 ?? 0u : 0u);
                content.TrustIndex             = TryGetTrustIndex(listDawnContent.Where(dawnContent => dawnContent.Unknown13).IndexOf(x => x.Content.Value.RowId == contentFinderCondition.RowId), contentFinderCondition.TerritoryType.Value.ExVersion.Value.RowId, out int trustIndex) ? trustIndex : -1;
                content.VariantContent         = ListVVDContent.Any(variantContent => variantContent        == contentFinderCondition.TerritoryType.Value.RowId);
                content.VVDIndex               = ListVVDContent.FindIndex(variantContent => variantContent  == contentFinderCondition.TerritoryType.Value.RowId);
                content.GCArmyContent          = ListGCArmyContent.Any(gcArmyContent => gcArmyContent       == contentFinderCondition.TerritoryType.Value.RowId);
                content.GCArmyIndex            = ListGCArmyContent.FindIndex(gcArmyContent => gcArmyContent == contentFinderCondition.TerritoryType.Value.RowId);

                if (contentFinderCondition.ContentType.Value.RowId == 2)
                    content.DutyModes |= DutyMode.Regular;

                if (contentFinderCondition.ContentType.Value.RowId == 4)
                    content.DutyModes |= DutyMode.Trial;

                if (contentFinderCondition.ContentType.Value.RowId == 5)
                    content.DutyModes |= DutyMode.Raid;

                if (contentFinderCondition.ContentType.Value.RowId == 30 && contentFinderCondition.TerritoryType.Value.RowId.EqualsAny(ListVVDContent))
                    content.DutyModes |= DutyMode.Variant;

                if (contentFinderCondition.TerritoryType.Value.RowId.EqualsAny(ListGCArmyContent))
                    content.DutyModes |= DutyMode.Squadron;

                if (content.DawnIndex > -1 && listDawnParticipableContent.GetSubrowCount(dawnContent!.Value.RowId) > 1)
                    content.DutyModes |= DutyMode.Support;

                if (content.TrustIndex > -1)
                    content.DutyModes |= DutyMode.Trust;

                if (content.DutyModes.HasFlag(DutyMode.Trust))
                {
                    content.TrustMembers.Add(TrustHelper.Members[TrustMemberName.Alphinaud]);
                    content.TrustMembers.Add(TrustHelper.Members[TrustMemberName.Alisaie]);
                    content.TrustMembers.Add(TrustHelper.Members[TrustMemberName.Thancred]);
                    content.TrustMembers.Add(TrustHelper.Members[TrustMemberName.Urianger]);
                    content.TrustMembers.Add(TrustHelper.Members[TrustMemberName.Yshtola]);
                    content.TrustMembers.Add(TrustHelper.Members[content.ExVersion == 3 ?
                                                                      TrustMemberName.Ryne :
                                                                      TrustMemberName.Estinien
                                                                 ]);

                    content.TrustMembers.Add(TrustHelper.Members[TrustMemberName.Graha]);
                    if (content.TerritoryType is >= 1097 and <= 1164)
                        content.TrustMembers.Add(TrustHelper.Members[TrustMemberName.Zero]);
                    if (content.ExVersion == 5)
                        content.TrustMembers.Add(TrustHelper.Members[TrustMemberName.Krile]);
                }

                DictionaryContent.Add(contentFinderCondition.TerritoryType.Value.RowId, content);
            }
            
            DictionaryContent = DictionaryContent.OrderBy(content => content.Value.ExVersion).ThenBy(content => content.Value.ClassJobLevelRequired).ThenBy(content => content.Value.TerritoryType).ToDictionary();
        }

        public static bool CanRun(this Content content, short level = -1, bool? trust = null, bool trustCheckLevels = true, bool? unsync = null)
        {
            if ((Player.Available ? Player.Object.GetRole() : CombatRole.NonCombat) == CombatRole.NonCombat)
                return false;

            if (!UIState.IsInstanceContentUnlocked(content.Id))
                return false;

            if (level < 0) 
                level = PlayerHelper.GetCurrentLevelFromSheet();

            if (content.ClassJobLevelRequired > level                                   ||
                !ContentPathsManager.DictionaryPaths.ContainsKey(content.TerritoryType) ||
                content.ItemLevelRequired > InventoryHelper.CurrentItemLevel)
                return false;


            trust ??= Plugin.Configuration.DutyModeEnum == DutyMode.Trust;
            if (trust.Value)
                if (!content.CanTrustRun(trustCheckLevels))
                    return false;

            unsync ??= Plugin.Configuration.Unsynced && Plugin.Configuration.DutyModeEnum.EqualsAny(DutyMode.Raid, DutyMode.Regular, DutyMode.Trial);

            if (unsync.Value)
                if (content.ExVersion == CurrentExVersion)
                    return false;

            return true;

        }

        /// <summary>回傳 <see cref="CanRun"/> 第一個不成立的條件（已在地化），只給介面說明用。</summary>
        /// <remarks>判斷順序與參數預設必須和 <see cref="CanRun"/> 一致（改一邊要同步另一邊）。
        /// 條件全成立時回 Known=false 的「原因不明」，代表兩者已不同步。</remarks>
        public static (string Text, bool Known) DescribeCannotRun(this Content content, short level = -1, bool? trust = null, bool trustCheckLevels = true, bool? unsync = null)
        {
            if ((Player.Available ? Player.Object.GetRole() : CombatRole.NonCombat) == CombatRole.NonCombat)
                return ("Current job is not a combat job".Loc(), true);

            if (!UIState.IsInstanceContentUnlocked(content.Id))
                return ("Duty not unlocked yet".Loc(), true);

            if (level < 0)
                level = PlayerHelper.GetCurrentLevelFromSheet();

            if (content.ClassJobLevelRequired > level)
                return ("Requires level ?? (current ??)".Loc(content.ClassJobLevelRequired, level), true);
            if (!ContentPathsManager.DictionaryPaths.ContainsKey(content.TerritoryType))
                return ("No path file for this duty".Loc(), true);
            ushort itemLevel = InventoryHelper.CurrentItemLevel;
            if (content.ItemLevelRequired > itemLevel)
                return ("Requires average item level ?? (current ??)".Loc(content.ItemLevelRequired, itemLevel), true);

            trust ??= Plugin.Configuration.DutyModeEnum == DutyMode.Trust;
            if (trust.Value)
            {
                if (!content.CanTrustRun(false))
                    return ("Trust is not unlocked for this duty".Loc(), true);
                if (!content.CanTrustRun(trustCheckLevels))
                    return content.TrustMembers.Any(tm => tm is { LevelIsSet: false, Available: true })
                        ? ("Trust member levels have not been read yet".Loc(), true)
                        : ("Fewer than 3 Trust members at level ?? for your role".Loc(content.ClassJobLevelRequired), true);
            }

            unsync ??= Plugin.Configuration.Unsynced && Plugin.Configuration.DutyModeEnum.EqualsAny(DutyMode.Raid, DutyMode.Regular, DutyMode.Trial);

            if (unsync.Value && content.ExVersion == CurrentExVersion)
                return ("Unsynced is not supported for Dawntrail duties".Loc(), true);

            return ("Reason unknown".Loc(), false);
        }
    }
}
