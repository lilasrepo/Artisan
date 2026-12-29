using Artisan.GameData;
using Artisan.CraftingLists;
using Artisan.CraftingLogic;
using Artisan.GameInterop;
using Dalamud.Game.Text;
using Dalamud.Game.Text.SeStringHandling;
using Dalamud.Game.Text.SeStringHandling.Payloads;
using ECommons.DalamudServices;
using ECommons.Logging;
using System.Collections.Generic;
using System.Linq;
using Item = Lumina.Excel.Sheets.Item;

namespace Artisan.Autocraft
{
    // TODO: this should be all moved to appropriate places
    public static class EnduranceCraftWatcher
    {
        public static void Setup()
        {
            Crafting.CraftStarted += OnCraftStarted;
            Crafting.CraftFinished += OnCraftFinished;
            Crafting.QuickSynthProgress += OnQuickSynthProgress;
            Svc.Chat.ChatMessage += ScanForHQItems;
        }

        // TODO(api13): upstream HEAD moved this to the API15-only IHandleableChatMessage delegate form;
        // TC_ok/_dalamud_api13's Dalamud.dll has no Dalamud.Game.Chat namespace at all. Reverted to the
        // classic Svc.Chat.ChatMessage delegate signature (proven at this pin) and kept the new logic.
        private static void ScanForHQItems(XivChatType type, int timestamp, ref SeString sender, ref SeString message, ref bool isHandled)
        {
            if (type == (XivChatType)2242 && Crafting.CurState == Crafting.State.WaitFinish)
            {
                var item = message.Payloads.FirstOrDefault(x => x.Type == PayloadType.Item) as ItemPayload;
                if (item is not null && item.IsHQ && Endurance.Enable)
                    Endurance.CraftedHQ++;

                if (item is not null && LuminaSheets.Sheet<Item>().GetRow(item.Item.RowId).CanBeHq &&
                    Endurance.Enable && P.Config.EnduranceStopNQ && !item.IsHQ)
                {
                    if (Crafting.CurCraft is not null)
                    {
                        var config = P.Config.RecipeConfigs.GetValueOrDefault(Crafting.CurCraft.Recipe.RowId) ?? new();
                        if (config.CurrentSolverType.Contains("Progress"))
                            return;
                    }

                    Endurance.ToggleEndurance(false);
                    Svc.Toasts.ShowError(EnduranceStrings.YouCraftedANonHQItemDisabling);
                    DuoLog.Error(EnduranceStrings.YouCraftedANonHQItemDisabling);
                }
            }
        }

        public static void Dispose()
        {
            Crafting.CraftStarted -= OnCraftStarted;
            Crafting.CraftFinished -= OnCraftFinished;
            Crafting.QuickSynthProgress -= OnQuickSynthProgress;
            Svc.Chat.ChatMessage -= ScanForHQItems;
        }

        // The list whose craft is under way, so it still loses the craft if the list is stopped before the craft ends.
        private static NewCraftingList? listOfCurrentCraft;

        private static void OnCraftStarted(Lumina.Excel.Sheets.Recipe recipe, CraftState craft, StepState initialStep, bool trial)
        {
            listOfCurrentCraft = CraftingListUI.Processing && recipe.RowId == CraftingListUI.CurrentProcessedItem ? CraftingListUI.selectedList : null;
        }

        private static void OnCraftFinished(Lumina.Excel.Sheets.Recipe? recipe, CraftState craft, StepState finalStep, bool cancelled)
        {
            Svc.Log.Debug($"Craft Finished");

            var listStoppedMidCraft = listOfCurrentCraft;
            listOfCurrentCraft = null;
            if (!CraftingListUI.Processing && listStoppedMidCraft != null && !cancelled && recipe != null && finalStep.Progress >= craft.CraftProgress)
                CraftingListFunctions.RemoveCraftedItem(listStoppedMidCraft, recipe.Value.RowId);

            if (CraftingListUI.Processing)
            {
                // A craft made by hand while the list is paused isn't one of the list's, unless it's the very recipe the list is on.
                var isListsCraft = recipe == null || recipe.Value.RowId == CraftingListUI.CurrentProcessedItem;
                if (!cancelled && isListsCraft)
                {
                    Svc.Log.Verbose("Advancing Crafting List");
                    var isCompleted = finalStep.Progress >= craft.CraftProgress;
                    if (isCompleted && recipe != null)
                        CraftingListFunctions.RemoveCraftedItem(recipe.Value.RowId);
                    CraftingListFunctions.CurrentIndex++;
                }
                if (cancelled)
                {
                    CraftingListFunctions.Paused = true;
                    CraftingListFunctions.CLTM.Abort();
                }
            }

            if (Endurance.Enable)
            {
                if (!cancelled && finalStep.Progress >= craft.CraftProgress)
                    Endurance.Crafted++;
                else if (!cancelled)
                    Endurance.Failed++;

                if (cancelled)
                {
                    Endurance.ToggleEndurance(false);
                    Svc.Toasts.ShowError(EnduranceStrings.YouveCancelledACraftDisablingEndurance);
                    DuoLog.Error(EnduranceStrings.YouveCancelledACraftDisablingEndurance);
                }
                else if (finalStep.Progress < craft.CraftProgress && P.Config.EnduranceStopFail)
                {
                    Endurance.ToggleEndurance(false);
                    Svc.Toasts.ShowError(EnduranceStrings.YouFailedACraftDisablingEndurance);
                    DuoLog.Error(EnduranceStrings.YouFailedACraftDisablingEndurance);
                }
                else if (P.Config.CraftingX && P.Config.CraftX > 0)
                {
                    P.Config.CraftX -= 1;
                    if (P.Config.CraftX == 0)
                        Endurance.FinishRun();
                }
            }
        }

        private static void OnQuickSynthProgress(int cur, int max)
        {
            if (cur == 0)
                return;

            if (CraftingListUI.Processing)
            {
                CraftingListFunctions.RemoveCraftedItem(CraftingListUI.CurrentProcessedItem);
                CraftingListFunctions.CurrentIndex++;
            }
            if (Endurance.Enable)
                Endurance.Crafted++;
            if (Endurance.Enable && P.Config.CraftingX && P.Config.CraftX > 0)
                P.Config.CraftX--;

            if (cur == max)
            {
                Operations.CloseQuickSynthWindow();
            }
        }
    }
}
