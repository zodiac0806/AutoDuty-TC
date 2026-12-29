using Dalamud.Plugin.Services;
using ECommons.DalamudServices;
using FFXIVClientStructs.FFXIV.Client.Game;
using System.Collections.Generic;
using System.Linq;
using ECommons.Throttlers;
using ECommons.LanguageHelpers;

namespace AutoDuty.Helpers
{
    using FFXIVClientStructs.FFXIV.Client.UI.Misc;
    using Lumina.Excel.Sheets;

    internal class CofferHelper : ActiveHelperBase<CofferHelper>
    {
        private readonly Dictionary<uint, int> doneItems = [];
        private          int           initialGearset;
        private          bool          switchedGearset;
        private          bool          noSwitchBackNotified;

        internal override unsafe void Start()
        {
            base.Start();
            // RaptureGearsetModule.Instance() 是手寫取得子,UIModule 尚未建立時會回 null。
            // 取不到就記成 -1(未知),讓下面的「換回原本裝備組」整段不執行 —— 絕不能拿 0 當備援,
            // 那會在收工時把使用者切到第 0 組裝備。
            // 沒有使用中的套裝時遊戲記成 255,同樣記成 -1:拿它去 EquipGearset 只會每秒印一次「指定的套裝存在問題。」直到逾時。
            RaptureGearsetModule* startModule = RaptureGearsetModule.Instance();
            this.initialGearset = startModule != null && PlayerHelper.IsUsableGearset(startModule, startModule->CurrentGearsetIndex)
                                      ? startModule->CurrentGearsetIndex
                                      : -1;
            if (startModule != null && this.initialGearset < 0)
                this.InfoLog($"No usable gearset at start (index {startModule->CurrentGearsetIndex}); will not switch back afterwards");
            this.switchedGearset      = false;
            this.noSwitchBackNotified = false;
            this.doneItems.Clear();
        }

        protected override string Name        { get; } = nameof(CofferHelper);
        protected override string DisplayName { get; } = "Opening Coffers";

        protected override unsafe void HelperUpdate(IFramework framework)
        {
            if (!this.UpdateBase())
                return;

            if (Conditions.Instance()->Mounted)
            {
                DebugLog("Dismount");
                ActionManager.Instance()->UseAction(ActionType.GeneralAction, 23);
                return;
            }

            if (InventoryManager.Instance()->GetEmptySlotsInBag() < 1)
            {
                this.DebugLog("No empty slots");
                this.Stop();
                return;
            }

            if (PlayerHelper.IsCasting || !PlayerHelper.IsReadyFull || Player.IsBusy)
                return;

            this.DebugLog("Checking items");

            IEnumerable <InventoryItem> items = InventoryHelper.GetInventorySelection(InventoryHelper.Bag)
                                                               .Where(iv =>
                                                                      {
                                                                          Item? excelItem = InventoryHelper.GetExcelItem(iv.ItemId);
                                                                          this.DebugLog($"checking item: {iv.ItemId} in {iv.Container} {iv.Slot}");
                                                                          return iv.ItemId > 0 && (!this.doneItems.ContainsKey(iv.ItemId) || this.doneItems[iv.ItemId] != iv.Quantity) && excelItem.HasValue && ValidCoffer(excelItem.Value);
                                                                      });


            // module 在底下多處被解參考,而 Instance() 在 UIModule 尚未建立時會回 null。判空後同幀即用;
            // 為 null 時本 tick 不動作,下 tick 重試(每幀熱路徑,不寫 log),逾時由 Start() 排的 TimeOut 收尾。
            RaptureGearsetModule* module = RaptureGearsetModule.Instance();
            if (module == null)
                return;

            if (items.Any())
            {
                this.DebugLog("item found");
                if (Plugin.Configuration.AutoOpenCoffersGearset != null && module->CurrentGearsetIndex != Plugin.Configuration.AutoOpenCoffersGearset)
                {
                    this.DebugLog("change gearset");
                    if (!module->IsValidGearset((int)Plugin.Configuration.AutoOpenCoffersGearset))
                    {
                        this.DebugLog("invalid gearset");
                        Plugin.Configuration.AutoOpenCoffersGearset = null;
                        Plugin.Configuration.Save();
                    } else
                    {
                        module->EquipGearset(Plugin.Configuration.AutoOpenCoffersGearset.Value);
                        this.switchedGearset = true;
                        return;
                    }
                }

                InventoryItem item = items.First();

                InventoryHelper.UseItem(item.ItemId);

                if (!PlayerHelper.IsCasting)
                {
                    this.DebugLog("failed to use item");
                    return;
                }

                this.DebugLog("item used");
                this.doneItems[item.ItemId] = item.Quantity;

            } else if (this.initialGearset >= 0 && this.initialGearset != module->CurrentGearsetIndex)
            {
                if (!EzThrottler.Throttle("CofferChangeBack", 1000))
                    return;

                if (!PlayerHelper.IsUsableGearset(module, this.initialGearset))
                {
                    this.NotifyNoSwitchBack("Opening coffers: the original gearset no longer exists, so it will not switch back and stays on the current gearset.".Loc());
                    this.Stop();
                    return;
                }

                this.DebugLog("change back to original gearset");
                module->EquipGearset(this.initialGearset);
            }
            else
            {
                if (this.switchedGearset && this.initialGearset < 0)
                    this.NotifyNoSwitchBack("Opening coffers: no gearset was in use when this started, so it will not switch back and stays on the coffer gearset.".Loc());
                this.DebugLog("no items found");
                this.Stop();
            }
        }

        private void NotifyNoSwitchBack(string message)
        {
            this.InfoLog($"Not switching back to original gearset (index {this.initialGearset})");
            if (this.noSwitchBackNotified)
                return;
            this.noSwitchBackNotified = true;
            Svc.Chat.Print(message, "AutoDuty");
        }

        internal static bool ValidCoffer(Item item) => // Miscellany
            item.ItemAction.RowId is 1085 or 388 && item.ItemUICategory.RowId is 61 && (!Plugin.Configuration.AutoOpenCoffersBlacklistUse || !Plugin.Configuration.AutoOpenCoffersBlacklist.ContainsKey(item.RowId));
    }
}