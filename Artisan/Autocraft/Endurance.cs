using Dalamud.Interface.Utility.Raii;
using Dalamud.Interface;
using Artisan.UI;
using Artisan.CraftingLists;
using Artisan.CraftingLogic.Solvers;
using Artisan.GameInterop;
using Artisan.GameData;
using Artisan.GameData.Character;
using Dalamud.Game.ClientState.Conditions;
using Dalamud.Game.Text.SeStringHandling;
using Dalamud.Interface.Components;
using ECommons;
using ECommons.Automation;
using ECommons.CircularBuffers;
using ECommons.DalamudServices;
using ECommons.ExcelServices;
using ECommons.Logging;
using Dalamud.Bindings.ImGui;
using FFXIVClientStructs.FFXIV.Client.Game;
using Lumina.Excel.Sheets;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Numerics;
using static ECommons.GenericHelpers;

namespace Artisan.Autocraft
{
    public class EnduranceIngredients
    {
        public int HQSet { get; set; }
        public int NQSet { get; set; }
    }

    internal static unsafe class Endurance
    {
        internal static bool IPCOverride = false;
        internal static CircularBuffer<long> Errors = new(5);
        static CircularBuffer<long> FailedStarts = new(5);

        internal static ushort RecipeID
        {
            get;
            set
            {
                if (field != value)
                {
                    P.Config.CraftingX = false;
                    P.Config.CraftX = 0;
                }
                field = value;
            }
        }

        internal static EnduranceIngredients[] SetIngredients = new EnduranceIngredients[6];

        internal static bool Enable
        {
            get => enable;
            set
            {
                enable = value;
            }
        }

        internal static string RecipeName
        {
            get => RecipeID == 0 ? "No Recipe Selected" : LuminaSheets.RecipeSheet[RecipeID].ItemResult.Localized().Name.ToDalamudString().ToString().Trim();
        }

        /// <summary>How many crafts the run in progress set out to make, when it is a "craft X times" run; 0 otherwise.</summary>
        internal static int RunTotal;

        internal static int Crafted;
        internal static int CraftedHQ;
        internal static int Failed;
        private static long runStartedAt;

        internal static TimeSpan Elapsed => TimeSpan.FromMilliseconds(Environment.TickCount64 - runStartedAt);

        /// <summary>
        ///     The player stopping Repeat Crafting. Stops it, and if a quick synthesis is under way, quits that too
        ///     (the window's Quit button) rather than letting the rest of the batch run on.
        /// </summary>
        internal static void StopByPlayer()
        {
            ToggleEndurance(false);
            // The timer is told, so it counts down only the synthesis the game still finishes
            if (Crafting.CurState == Crafting.State.QuickCraft && Operations.CloseQuickSynthWindow())
                QuickSynthTiming.StoppedRepeating();
        }

        internal static void ToggleEndurance(bool enable)
        {
            if (RecipeID > 0 && enable)
            {
                if (!Enable)
                {
                    RunTotal = P.Config.CraftingX ? P.Config.CraftX : 0;
                    Crafted = CraftedHQ = Failed = 0;
                    runStartedAt = Environment.TickCount64;
                    QuickSynthTiming.RunStarted();
                }
                Enable = enable;
            }
            else if (Enable)
            {
                Svc.Log.Debug("Endurance toggled off");
                Enable = false;
                RunTotal = 0;
                IPCOverride = false;
                PreCrafting.Tasks.Clear();
            }
        }

        /// <summary>The run ending by itself, as opposed to being stopped by the player or an error.</summary>
        internal static void FinishRun(string? reason = null)
        {
            ToggleEndurance(false);
            P.Config.CraftingX = false;
            if (reason != null)
                DuoLog.Information(reason);
            if (P.Config.PlaySoundFinishEndurance)
                SoundPlayer.Play(P.Config.RepeatFinishedSound);
            if (P.Config.ExitCraftStanceEndurance)
                PreCrafting.Tasks.Add((() => PreCrafting.TaskExitCraft(), default));
            if (P.Config.EnduranceRunFinishCommand && IsChatCommand(P.Config.EnduranceFinishCommand))
                PreCrafting.Tasks.Add((TaskRunFinishCommand, TimeSpan.FromMilliseconds(200)));
        }

        private static bool IsChatCommand(string text) => text.Trim().StartsWith('/');

        private static PreCrafting.TaskResult TaskRunFinishCommand()
        {
            if (Crafting.CurState is not (Crafting.State.IdleNormal or Crafting.State.IdleBetween))
                return PreCrafting.TaskResult.Retry;

            try
            {
                Chat.SendMessage(P.Config.EnduranceFinishCommand.Trim());
            }
            catch (Exception ex)
            {
                ex.Log("Repeat Crafting finish command");
            }
            return PreCrafting.TaskResult.Done;
        }

        internal static int OwnedCount(Recipe recipe)
        {
            var inventory = InventoryManager.Instance();
            var item = recipe.ItemResult.RowId;
            return inventory->GetInventoryItemCount(item) + inventory->GetInventoryItemCount(item, true);
        }

        private static int CraftsToReachOwnedTarget(Recipe recipe) =>
            (int)Math.Ceiling(Math.Max(0, P.Config.EnduranceOwnedTarget - OwnedCount(recipe)) / (double)Math.Max(1, (int)recipe.AmountResult));

        private static string? StopConditionReached(Recipe recipe)
        {
            if (P.Config.EnduranceStopAtOwned && OwnedCount(recipe) >= P.Config.EnduranceOwnedTarget)
                return string.Format(EnduranceStrings.StoppedOwnedTarget, OwnedCount(recipe), RecipeName);
            if (P.Config.EnduranceTimeLimit && Elapsed.TotalMinutes >= P.Config.EnduranceTimeLimitMinutes)
                return string.Format(EnduranceStrings.StoppedTimeLimit, P.Config.EnduranceTimeLimitMinutes);
            return null;
        }

        private static int QuickSynthAmount(Recipe recipe)
        {
            var amount = P.Config.CraftingX ? P.Config.CraftX : 99;
            if (P.Config.EnduranceStopAtOwned)
                amount = Math.Min(amount, CraftsToReachOwnedTarget(recipe));
            return Math.Max(1, amount);
        }

        internal static void Dispose()
        {
            Svc.Toasts.ErrorToast -= Toasts_ErrorToast;
            Svc.Toasts.ErrorToast -= CheckNonMaxQuantityModeFinished;
        }

        internal static void Draw()
        {
            try
            {
                if (CraftingListUI.Processing)
                {
                    using (Widgets.Card("enduranceProcessing"))
                    {
                        ImGui.PushStyleColor(ImGuiCol.Text, Theme.TextMuted);
                        ImGui.TextWrapped(EnduranceStrings.ProcessingList);
                        ImGui.PopStyleColor();
                    }
                    return;
                }

                Widgets.PageHeader(Dalamud.Interface.FontAwesomeIcon.Redo, CommonStrings.Endurance, EnduranceStrings.EnduranceModeIsArtisansWayToRepeat);

                DrawStatusCard();

                using (Widgets.Card("enduranceAutomation"))
                {
                    Widgets.SectionHeader(FontAwesomeIcon.Robot, SettingsStrings.Automation);

                    bool repairs = P.Config.Repair;
                    if (Widgets.ToggleSwitchLabeled(CommonStrings.AutomaticRepairs, ref repairs))
                    {
                        P.Config.Repair = repairs;
                        P.Config.Save();
                    }
                    ImGuiComponents.HelpMarker(string.Format(CommonStrings.IfEnabledArtisanWillAutomaticallyRepairYour, RepairManager.GetMinEquippedPercent(), RepairManager.GetNPCRepairPrice()));
                    if (P.Config.Repair)
                    {
                        using (SubOption())
                        {
                            ImGui.SetNextItemWidth(MathF.Min(Theme.Px(260f), ImGui.GetContentRegionAvail().X));
                            int percent = P.Config.RepairPercent;
                            if (ImGui.SliderInt("##repairp", ref percent, 10, 100, $"%d%%"))
                            {
                                P.Config.RepairPercent = percent;
                                P.Config.Save();
                            }

                            if (Widgets.ToggleSwitchLabeled(SettingsStrings.DisableEnduranceIfUnableToRepair, ref P.Config.DisableEnduranceNoRepair))
                                P.Config.Save();
                        }
                    }

                    var materiaUnlocked = CharacterInfo.MateriaExtractionUnlocked();
                    using (ImRaii.Disabled(!materiaUnlocked))
                    {
                        bool materia = P.Config.Materia;
                        if (Widgets.ToggleSwitchLabeled(CommonStrings.AutomaticallyExtractMateria, ref materia))
                        {
                            P.Config.Materia = materia;
                            P.Config.Save();
                        }
                    }
                    ImGuiComponents.HelpMarker(materiaUnlocked
                        ? CommonStrings.WillAutomaticallyExtractMateriaFromAnyEquipped
                        : CommonStrings.ThisCharacterHasNotUnlockedMateriaExtraction);

                    if (Widgets.ToggleSwitchLabeled(EnduranceStrings.UseQuickSynthesisWherePossible, ref P.Config.QuickSynthMode))
                    {
                        P.Config.Save();
                    }

                    if (Widgets.ToggleSwitchLabeled(EnduranceStrings.MaxQuantityMode, ref P.Config.MaxQuantityMode))
                    {
                        P.Config.Save();
                    }
                    ImGuiComponents.HelpMarker(EnduranceStrings.WillSetIngredientsForYouToMaximise);
                }

                using (Widgets.Card("enduranceLimits"))
                {
                    Widgets.SectionHeader(FontAwesomeIcon.StopCircle, EnduranceStrings.WhenToStop);

                    Widgets.ToggleSwitchLabeled(EnduranceStrings.CraftOnlyXTimes, ref P.Config.CraftingX);
                    if (P.Config.CraftingX)
                    {
                        using (SubOption())
                        {
                            ImGui.AlignTextToFramePadding();
                            ImGui.PushStyleColor(ImGuiCol.Text, Theme.TextMuted);
                            ImGui.TextUnformatted(EnduranceStrings.NumberOfTimes);
                            ImGui.PopStyleColor();
                            ImGui.SameLine();
                            ImGui.SetNextItemWidth(MathF.Min(Theme.Px(160f), ImGui.GetContentRegionAvail().X));
                            if (ImGui.InputInt("###TimesRepeat", ref P.Config.CraftX))
                            {
                                if (P.Config.CraftX < 0)
                                    P.Config.CraftX = 0;
                            }
                        }
                    }

                    DrawStopAtOwned();
                    DrawTimeLimit();

                    bool stopIfFail = P.Config.EnduranceStopFail;
                    if (Widgets.ToggleSwitchLabeled(EnduranceStrings.DisableEnduranceModeUponFailedCraft, ref stopIfFail))
                    {
                        P.Config.EnduranceStopFail = stopIfFail;
                        P.Config.Save();
                    }

                    bool stopIfNQ = P.Config.EnduranceStopNQ;
                    if (Widgets.ToggleSwitchLabeled(EnduranceStrings.DisableEnduranceModeUponCraftingAnNQ, ref stopIfNQ))
                    {
                        P.Config.EnduranceStopNQ = stopIfNQ;
                        P.Config.Save();
                    }

                    if (Widgets.ToggleSwitchLabeled(SettingsStrings.DisableEnduranceAndPauseListsWhenDuty, ref P.Config.RequestToStopDuty))
                        P.Config.Save();
                    if (P.Config.RequestToStopDuty)
                    {
                        using (SubOption())
                        {
                            if (Widgets.ToggleSwitchLabeled(SettingsStrings.ResumeEnduranceAndUnpauseListsWhenDone, ref P.Config.RequestToResumeDuty))
                                P.Config.Save();
                            if (P.Config.RequestToResumeDuty)
                            {
                                ImGui.SetNextItemWidth(MathF.Min(Theme.Px(260f), ImGui.GetContentRegionAvail().X));
                                if (ImGui.SliderInt($"{SettingsStrings.DelayBeforeResumingSeconds}###enduranceResumeDelay", ref P.Config.RequestToResumeDelay, 5, 60))
                                    P.Config.Save();
                            }
                        }
                    }
                }

                using (Widgets.Card("enduranceFinished"))
                {
                    Widgets.SectionHeader(FontAwesomeIcon.FlagCheckered, EnduranceStrings.WhenFinished);

                    if (Widgets.ToggleSwitchLabeled(EnduranceStrings.ExitCraftingStanceAfterCompletion, ref P.Config.ExitCraftStanceEndurance))
                    {
                        P.Config.Save();
                    }

                    SoundPlayer.DrawSoundToggle("endurance", SettingsStrings.PlaySoundAfterFinishingEndurance, ref P.Config.PlaySoundFinishEndurance, P.Config.RepeatFinishedSound);
                    if (P.Config.PlaySoundFinishEndurance)
                        using (SubOption())
                            SoundPlayer.DrawVolume("endurance");

                    DrawFinishCommand();
                }
            }
            catch { }
        }

        internal static void DrawStopAtOwned(string id = "endurance")
        {
            if (Widgets.ToggleSwitchLabeled($"{EnduranceStrings.StopAtOwned}###{id}StopAtOwned", ref P.Config.EnduranceStopAtOwned))
                P.Config.Save();
            ImGuiComponents.HelpMarker(EnduranceStrings.StopAtOwnedHelp);
            if (P.Config.EnduranceStopAtOwned)
                NumberSubOption(EnduranceStrings.Amount, $"{id}OwnedTarget", ref P.Config.EnduranceOwnedTarget, 1);
        }

        internal static void DrawTimeLimit(string id = "endurance")
        {
            if (Widgets.ToggleSwitchLabeled($"{EnduranceStrings.StopAfterTimeLimit}###{id}TimeLimit", ref P.Config.EnduranceTimeLimit))
                P.Config.Save();
            if (P.Config.EnduranceTimeLimit)
                NumberSubOption(EnduranceStrings.Minutes, $"{id}TimeLimitMinutes", ref P.Config.EnduranceTimeLimitMinutes, 1);
        }

        internal static void DrawFinishCommand(string id = "endurance")
        {
            if (Widgets.ToggleSwitchLabeled($"{EnduranceStrings.RunCommandWhenFinished}###{id}FinishCommand", ref P.Config.EnduranceRunFinishCommand))
                P.Config.Save();
            ImGuiComponents.HelpMarker(EnduranceStrings.RunCommandWhenFinishedHelp);
            if (!P.Config.EnduranceRunFinishCommand)
                return;

            using (SubOption())
            {
                ImGui.SetNextItemWidth(MathF.Min(Theme.Px(320f), ImGui.GetContentRegionAvail().X));
                if (ImGui.InputTextWithHint($"###{id}FinishCommandText", "/echo Done! <se.1>", ref P.Config.EnduranceFinishCommand, 500))
                    P.Config.Save();
                if (P.Config.EnduranceFinishCommand.Trim().Length > 0 && !IsChatCommand(P.Config.EnduranceFinishCommand))
                {
                    ImGui.PushStyleColor(ImGuiCol.Text, Theme.Warning);
                    ImGui.TextWrapped(EnduranceStrings.CommandMustStartWithSlash);
                    ImGui.PopStyleColor();
                }
            }
        }

        private static void NumberSubOption(string label, string id, ref int value, int min)
        {
            using (SubOption())
            {
                ImGui.AlignTextToFramePadding();
                ImGui.PushStyleColor(ImGuiCol.Text, Theme.TextMuted);
                ImGui.TextUnformatted(label);
                ImGui.PopStyleColor();
                ImGui.SameLine();
                ImGui.SetNextItemWidth(MathF.Min(Theme.Px(160f), ImGui.GetContentRegionAvail().X));
                if (ImGui.InputInt($"###{id}", ref value))
                {
                    value = Math.Max(min, value);
                    P.Config.Save();
                }
            }
        }

        /// <summary>Indents a control so it sits under the label of the toggle above it; dispose to undo.</summary>
        internal static IDisposable SubOption() =>
            ImRaii.PushIndent(ImGui.GetFrameHeight() * 0.8f * 1.8f + Theme.Px(Theme.Space.Sm), false);

        /// <summary>
        ///     While a run is going: the switch to stop it and the run's progress, ringed with the accent gradient.
        ///     Nothing at all otherwise, since a run is started from the crafting log and not from here.
        /// </summary>
        private static void DrawStatusCard()
        {
            if (!Enable)
                return;

            using (Widgets.Card("enduranceStatus", Theme.Space.Lg))
            {
                ImGui.TextUnformatted(RecipeName);

                var stillOn = true;
                if (Widgets.ToggleSwitchLabeled(EnduranceStrings.EnableEnduranceMode, ref stillOn) && !stillOn)
                    StopByPlayer();

                DrawRunProgress(LuminaSheets.RecipeSheet[RecipeID]);

                var min = ImGui.GetWindowPos();
                Widgets.GradientOutline(min, min + ImGui.GetWindowSize(), Theme.Px(Theme.Radius.Md), Theme.Px(2f), 1f);
            }
        }

        private static void DrawRunProgress(Recipe recipe)
        {
            int? craftsLeft = null;
            if (RunTotal > 0)
            {
                var done = RunTotal - P.Config.CraftX;
                CraftingWindow.LabelledBar(EnduranceStrings.Progress, $"{done} / {RunTotal}", done / (float)RunTotal, null);
                craftsLeft = P.Config.CraftX;
            }
            else if (P.Config.EnduranceStopAtOwned)
            {
                var owned = OwnedCount(recipe);
                var target = Math.Max(1, P.Config.EnduranceOwnedTarget);
                CraftingWindow.LabelledBar(EnduranceStrings.Owned, $"{owned} / {target}", owned / (float)target, null);
                craftsLeft = CraftsToReachOwnedTarget(recipe);
            }

            var elapsed = Elapsed;
            List<(string Text, Vector4 Colour)> badges = [(string.Format(EnduranceStrings.BadgeCrafted, Crafted), Theme.Accent)];
            if (CraftedHQ > 0)
                badges.Add((string.Format(EnduranceStrings.BadgeHQ, CraftedHQ), Theme.Success));
            if (Failed > 0)
                badges.Add((string.Format(EnduranceStrings.BadgeFailed, Failed), Theme.Danger));
            badges.Add((string.Format(EnduranceStrings.BadgeElapsed, FormatDuration(elapsed)), Theme.TextMuted));

            if (Crafted > 0)
            {
                var left = TimeSpan.FromTicks(elapsed.Ticks / Crafted * (craftsLeft ?? PreCrafting.GetNumberCraftable(recipe)));
                if (P.Config.EnduranceTimeLimit)
                    left = TimeSpan.FromTicks(Math.Min(left.Ticks, Math.Max(0, (TimeSpan.FromMinutes(P.Config.EnduranceTimeLimitMinutes) - elapsed).Ticks)));
                badges.Add((string.Format(EnduranceStrings.BadgeTimeLeft, FormatDuration(left)), Theme.TextMuted));
            }

            for (var i = 0; i < badges.Count; i++)
            {
                if (i > 0)
                {
                    ImGui.SameLine();
                    if (ImGui.GetContentRegionAvail().X < Widgets.BadgeWidth(badges[i].Text))
                        ImGui.NewLine();
                }
                Widgets.Badge(badges[i].Text, badges[i].Colour);
            }
        }

        private static string FormatDuration(TimeSpan time) => time.TotalHours >= 1
            ? string.Format("{0}h {1:D2}m", (int)time.TotalHours, time.Minutes)
            : string.Format("{0}m {1:D2}s", time.Minutes, time.Seconds);

        internal static void DrawRecipeData()
        {
            var curRec = Operations.GetSelectedRecipeEntry();
            if (curRec is null || curRec->RecipeId == 0)
                return;

            RecipeID = curRec->RecipeId;
            try
            {
                for (int i = 0; i < curRec->IngredientsSpan.Length; i++)
                {
                    var ing = curRec->IngredientsSpan[i];
                    if (ing.ItemId == 0)
                        break;
                    var nq = ing.NumAssignedNQ;
                    var hq = ing.NumAssignedHQ;

                    SetIngredients[i] = new EnduranceIngredients()
                    {
                        NQSet = nq,
                        HQSet = hq,
                    };

                    //Svc.Log.Debug($"Assigned {nq}NQ, {hq}HQ {ing.ItemId.NameOfItem()}");
                }
            }
            catch (Exception ex)
            {
                Svc.Log.Error(ex, "Setting Recipe ID");
                RecipeID = 0;
            }


        }

        internal static void Init()
        {
            Svc.Toasts.ErrorToast += Toasts_ErrorToast;
            Svc.Toasts.ErrorToast += CheckNonMaxQuantityModeFinished;
        }

        private static bool enable = false;
        private static void CheckNonMaxQuantityModeFinished(ref SeString message, ref bool isHandled)
        {
            if (!P.Config.MaxQuantityMode && Enable &&
                (message.GetText() == LuminaSheets.ClientSheet<LogMessage>()?.First(x => x.RowId == 1147).Text.GetText() ||
                 message.GetText() == LuminaSheets.ClientSheet<LogMessage>()?.First(x => x.RowId == 1146).Text.GetText() ||
                 message.GetText() == LuminaSheets.ClientSheet<LogMessage>()?.First(x => x.RowId == 1145).Text.GetText() ||
                 message.GetText() == LuminaSheets.ClientSheet<LogMessage>()?.First(x => x.RowId == 1144).Text.GetText()))
            {
                FinishRun();
            }
        }

        public static void Update()
        {
            if (!Enable) return;
            var needToRepair = P.Config.Repair && RepairManager.GetMinEquippedPercent() < P.Config.RepairPercent && (RepairManager.CanRepairAny() || RepairManager.RepairNPCNearby(out _));
            var quickSynthing = Crafting.CurState == Crafting.State.QuickCraft;
            if ((quickSynthing && Crafting.QuickSynthCompleted) || needToRepair ||
                (quickSynthing && StopConditionReached(LuminaSheets.RecipeSheet[RecipeID]) != null) ||
                (P.Config.Materia && Spiritbond.IsSpiritbondReadyAny() && CharacterInfo.MateriaExtractionUnlocked() && CharacterOther.GetInventoryFreeSlotCount() > 0))
            {
                Operations.CloseQuickSynthWindow();
            }

            if (!P.TM.IsBusy && Crafting.CurState is Crafting.State.IdleNormal or Crafting.State.IdleBetween)
            {
                var isCrafting = Svc.Condition[ConditionFlag.Crafting];
                var preparing = Svc.Condition[ConditionFlag.PreparingToCraft];
                var recipe = LuminaSheets.RecipeSheet[RecipeID];
                if (PreCrafting.Tasks.Count > 0)
                {
                    return;
                }

                if ((P.Config.CraftingX && P.Config.CraftX == 0) || PreCrafting.GetNumberCraftable(recipe) == 0)
                {
                    Svc.Log.Debug($"Run out items to craft {P.Config.CraftingX} {P.Config.CraftX} {PreCrafting.GetNumberCraftable(recipe)}");
                    FinishRun();
                    return;
                }

                if (StopConditionReached(recipe) is { } reason)
                {
                    FinishRun(reason);
                    return;
                }

                if (RecipeID == 0)
                {
                    Svc.Toasts.ShowError(EnduranceStrings.NoRecipeHasBeenSetForEndurance);
                    DuoLog.Error(EnduranceStrings.NoRecipeHasBeenSetForEndurance);
                    ToggleEndurance(false);
                    return;
                }

                if ((Job)LuminaSheets.RecipeSheet[RecipeID].CraftType.RowId + 8 != CharacterInfo.JobID)
                {
                    PreCrafting.equipGearsetLoops = 0;
                    PreCrafting.Tasks.Add((() => PreCrafting.TaskExitCraft(), TimeSpan.FromMilliseconds(200)));
                    PreCrafting.Tasks.Add((() => PreCrafting.TaskClassChange((Job)LuminaSheets.RecipeSheet[RecipeID].CraftType.RowId + 8), TimeSpan.FromMilliseconds(200)));
                    return;
                }

                bool needEquipItem = recipe.ItemRequired.RowId > 0 && !PreCrafting.IsItemEquipped(recipe.ItemRequired.RowId);
                if (needEquipItem)
                {
                    PreCrafting.equipAttemptLoops = 0;
                    PreCrafting.Tasks.Add((() => PreCrafting.TaskEquipItem(recipe.ItemRequired.RowId), TimeSpan.FromMilliseconds(200)));
                    return;
                }

                if (!Spiritbond.ExtractMateriaTask(P.Config.Materia))
                {
                    PreCrafting.Tasks.Add((() => PreCrafting.TaskExitCraft(), TimeSpan.FromMilliseconds(200)));
                    return;
                }

                if (P.Config.Repair && !RepairManager.ProcessRepair())
                {
                    PreCrafting.Tasks.Add((() => PreCrafting.TaskExitCraft(), TimeSpan.FromMilliseconds(200)));
                    return;
                }

                var config = P.Config.RecipeConfigs.GetValueOrDefault(RecipeID) ?? new();
                PreCrafting.CraftType type = CraftingLogic.CraftingProcessor.WantsQuickSynth(recipe, P.Config.QuickSynthMode) && recipe.CanQuickSynth && P.ri.HasRecipeCrafted(recipe.RowId) ? PreCrafting.CraftType.Quick : PreCrafting.CraftType.Normal;
                bool needConsumables = PreCrafting.NeedsConsumablesCheck(type, config, recipe);
                bool hasConsumables = PreCrafting.HasConsumablesCheck(config);

                if (P.Config.AbortIfNoFoodPot && needConsumables && !hasConsumables)
                {
                    PreCrafting.MissingConsumablesMessage(recipe, config);
                    ToggleEndurance(false);
                    return;
                }

                var skipping = ConsumableChecker.SkippingConsumablesByConfig(recipe);

                if (!skipping)
                {
                    bool needFood = config != default && ConsumableChecker.HasItem(config.RequiredFood, config.RequiredFoodHQ) && !ConsumableChecker.IsFooded(config);
                    bool needPot = config != default && ConsumableChecker.HasItem(config.RequiredPotion, config.RequiredPotionHQ) && !ConsumableChecker.IsPotted(config);
                    bool needManual = config != default && ConsumableChecker.HasItem(config.RequiredManual, false) && !ConsumableChecker.IsManualled(config);
                    bool needSquadronManual = config != default && ConsumableChecker.HasItem(config.RequiredSquadronManual, false) && !ConsumableChecker.IsSquadronManualled(config);

                    if (needFood || needPot || needManual || needSquadronManual)
                    {
                        if (!P.TM.IsBusy && !PreCrafting.Occupied())
                        {
                            // porting-note: upstream only exits the craft stance for manuals, but on TC the
                            // game refuses ANY item use while ConditionFlag.PreparingToCraft is set
                            // (GetActionStatus 579) -- the exact state Endurance sits in between crafts. Without
                            // the exit, TaskUseConsumables' CanUseAction stays false and it retries forever,
                            // silently. Same fix as CraftingList.ProcessList (2026-08-16); this second copy of
                            // the logic was missed then. TaskExitCraft is a no-op (Done) when already IdleNormal.
                            P.TM.Enqueue(() => PreCrafting.Tasks.Add((() => PreCrafting.TaskExitCraft(), TimeSpan.FromMilliseconds(200))));
                            P.TM.Enqueue(() => PreCrafting.Tasks.Add((() => PreCrafting.TaskUseConsumables(config, type), TimeSpan.FromMilliseconds(200))));
                            P.TM.EnqueueDelay(100);
                        }
                        return;
                    }
                }

                if (Crafting.CurState is Crafting.State.IdleBetween or Crafting.State.IdleNormal && !PreCrafting.Occupied())
                {
                    if (!P.TM.IsBusy)
                    {
                        PreCrafting.Tasks.Add((() => PreCrafting.TaskSelectRecipe(recipe), TimeSpan.FromMilliseconds(500)));

                        if (!CraftingListFunctions.RecipeWindowOpen() && !CraftingListFunctions.CosmicLogOpen()) return;

                        if (type == PreCrafting.CraftType.Quick)
                        {
                            P.TM.Enqueue(() => Operations.QuickSynthItem(QuickSynthAmount(recipe)), "EnduranceQSStart");
                            P.TM.Enqueue(() => Crafting.CurState is Crafting.State.WaitStart, "EnduranceQSWaitStart", new(timeLimitMS: 5000));
                        }
                        else if (type == PreCrafting.CraftType.Normal)
                        {
                            P.TM.EnqueueDelay(200);

                            if (P.Config.MaxQuantityMode)
                                P.TM.Enqueue(() => CraftingListFunctions.SetIngredients(), "EnduranceSetIngredientsNonLayout");
                            else
                                P.TM.Enqueue(() => CraftingListFunctions.SetIngredients(SetIngredients), "EnduranceSetIngredientsLayout");

                            // Quick synth mode, but this recipe's never been crafted: this craft unlocks it, so it only needs to finish
                            if (CraftingLogic.CraftingProcessor.UnlocksQuickSynth(recipe, P.Config.QuickSynthMode))
                                P.TM.Enqueue(() => CraftingListFunctions.StartUnlockingQuickSynth(recipe), "EnduranceUnlockQuickSynth");
                            P.TM.Enqueue(() => Operations.RepeatActualCraft(), "EnduranceNormalStart", new(timeLimitMS: 500));
                            P.TM.Enqueue(() => Crafting.CurState is Crafting.State.WaitStart, "EnduranceNormalWaitStart", new(timeLimitMS: 500));
                            P.TM.Enqueue(() =>
                            {
                                if (!RaphaelCache.InProgressAny())
                                {
                                    if (FailedStarts.Count() >= 5 && FailedStarts.All(x => x > Environment.TickCount64 - (10 * 1000)))
                                    {
                                        FailedStarts.Clear();
                                        if (Crafting.CurState is not Crafting.State.QuickCraft and not Crafting.State.InProgress and not Crafting.State.WaitStart)
                                        {
                                            if (!IPCOverride)
                                            {
                                                DuoLog.Error(EnduranceStrings.UnableToStartCraftingDisablingEndurance + (!P.Config.MaxQuantityMode ? " " + EnduranceStrings.PleaseEnableMaxQuantityModeOrSetIngredients : ""));
                                            }
                                            else
                                            {
                                                DuoLog.Error(EnduranceStrings.SomethingHasGoneWrongWhilstAnotherPlugin);
                                            }
                                            ToggleEndurance(false);
                                        }
                                    }
                                    else
                                    {
                                        FailedStarts.PushBack(Environment.TickCount64);
                                    }
                                }
                            });

                        }
                    }

                }
            }
        }

        private static void Toasts_ErrorToast(ref SeString message, ref bool isHandled)
        {
            if (Enable || (CraftingListUI.Processing && !CraftingListFunctions.Paused))
            {
                //foreach (uint errorId in UnableToCraftErrors)
                //{
                //    if (message.GetText() == LuminaSheets.ClientSheet<LogMessage>()?.First(x => x.RowId == errorId).Text.GetText())
                //    {
                //        Svc.Toasts.ShowError($"Current crafting mode has been {(Enable ? "disabled" : "paused")} due to unable to craft error.");
                //        DuoLog.Error($"Current crafting mode has been {(Enable ? "disabled" : "paused")} due to unable to craft error.");
                //        if (enable)
                //            ToggleEndurance(false);
                //        if (CraftingListUI.Processing)
                //            CraftingListFunctions.Paused = true;
                //        PreCrafting.Tasks.Add((() => PreCrafting.TaskExitCraft(), default));

                //        P.TM.Abort();
                //        CraftingListFunctions.CLTM.Abort();
                //    }
                //}

                Errors.PushBack(Environment.TickCount64);
                Svc.Log.Warning($"Error Warnings [{Errors.Count(x => x > Environment.TickCount64 - 10 * 1000)}]: {message}");
                if (Errors.Count() >= 5 && Errors.All(x => x > Environment.TickCount64 - 10 * 1000))
                {
                    Svc.Toasts.ShowError(Enable ? EnduranceStrings.CraftingModeDisabledTooManyErrors : EnduranceStrings.CraftingModePausedTooManyErrors);
                    DuoLog.Error(Enable ? EnduranceStrings.CraftingModeDisabledTooManyErrors : EnduranceStrings.CraftingModePausedTooManyErrors);
                    if (enable)
                        ToggleEndurance(false);
                    if (CraftingListUI.Processing)
                        CraftingListFunctions.Paused = true;
                    if (P.Config.PlaySoundError)
                        SoundPlayer.Play(P.Config.ErrorSound);
                    Errors.Clear();
                    PreCrafting.Tasks.Add((() => PreCrafting.TaskExitCraft(), default));

                    P.TM.Abort();
                    CraftingListFunctions.CLTM.Abort();
                }
            }
        }
    }
}
