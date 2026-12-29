using Artisan.CraftingLists;
using Artisan.UI;
using Artisan.GameInterop;
using Artisan.GameData;
using Artisan.GameData.Character;
using Dalamud.Bindings.ImGui;
using Dalamud.Game.Addon.Lifecycle;
using Dalamud.Game.Addon.Lifecycle.AddonArgTypes;
using Dalamud.Interface.Windowing;
using ECommons;
using ECommons.DalamudServices;
using ECommons.ExcelServices;
using ECommons.ImGuiMethods;
using FFXIVClientStructs.FFXIV.Client.UI;
using FFXIVClientStructs.FFXIV.Client.UI.Agent;
using FFXIVClientStructs.FFXIV.Component.GUI;
using Lumina.Excel.Sheets;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Numerics;
using System.Runtime.InteropServices;
using System.Text.RegularExpressions;
using static ECommons.GenericHelpers;

namespace Artisan.UI
{
    internal partial class RecipeWindowUI : Window // porting-note(api13): partial -- TC ImGui overlays in RecipeWindowUI.TcImGuiOverlays.cs
    {
        private static string search = string.Empty;
        private static bool searched = false;
        private static CraftMenuWindowUI? _craftMenuWindowUi = null;
        private static CraftMenuWindowUI? _cosmicCraftMenuWindowUi = null;

        internal static string Search
        {
            get => search;
            set
            {
                if (search != value)
                {
                    search = value;
                    searched = false;
                }
            }
        }

        public unsafe bool WindowVisible()
        {
            if (TryGetAddonByName<AddonRecipeNote>("RecipeNote", out var addon))
            {
                return addon->AtkUnitBase.IsVisible;
            }
            if (TryGetAddonByName<AddonGrandCompanySupplyList>("WKSRecipeNotebook", out var addon2))
            {
                return addon2->AtkUnitBase.IsVisible;
            }

            return false;
        }

        private RecipeWindowUI() : base("###RecipeWindow", ImGuiWindowFlags.AlwaysAutoResize | ImGuiWindowFlags.NoTitleBar | ImGuiWindowFlags.NoNavInputs | ImGuiWindowFlags.NoNavFocus | ImGuiWindowFlags.NoBackground | ImGuiWindowFlags.NoFocusOnAppearing)
        {
            Size = new Vector2(0, 0);
            Position = new Vector2(0, 0);
            IsOpen = true;
            ShowCloseButton = false;
            RespectCloseHotkey = false;
            DisableWindowSounds = true;
            SizeConstraints = new WindowSizeConstraints()
            {
                MaximumSize = new Vector2(0, 0),
            };
        }

        public override void Draw()
        {
            using var content = Theme.WindowContent();
            try
            {
                if (!WindowVisible() || !GenericHelpers.IsScreenReady())
                {
                    HideCraftingMenuWindow();
                    HideCosmicCraftingMenuWindow();
                    return;
                }

                DrawOptions();
                DrawSearchReplace();
                // TC-only (api13): ImGui replacements for the Compile-Removed UI/Native/* KamiToolKit nodes.
                DrawEnduranceCounter();
                DrawCosmicEnduranceCounter();
                DrawWorkshopOverlay();
                DrawSupplyMissionOverlay();
                DrawCosmicWindowOptions();
            }
            catch { }
        }

        /// <summary>The completion labels go on just before the game draws the Crafting Log, after it has refreshed its rows, so they never show without them.</summary>
        public static void SetupRecipeCompletion() => Svc.AddonLifecycle.RegisterListener(AddonEvent.PreDraw, "RecipeNote", OnRecipeNotePreDraw);

        public static void DisposeRecipeCompletion() => Svc.AddonLifecycle.UnregisterListener(AddonEvent.PreDraw, "RecipeNote", OnRecipeNotePreDraw);

        private static unsafe void OnRecipeNotePreDraw(AddonEvent type, AddonArgs args) => DrawRecipeCompletion((AtkUnitBase*)args.Addon.Address);

        private static unsafe void DrawRecipeCompletion(AtkUnitBase* addonPtr)
        {
            var curPage = AgentRecipeNote.Instance()->SelectedRecipeCategoryPage;

            if (AgentRecipeNote.Instance()->RecipeSearchOpen || (!P.Config.ShowLevelingRecipeProgress && !P.Config.ShowOtherRecipeProgress) || curPage > 1)
                return;

            if ((!P.Config.ShowLevelingRecipeProgress && curPage == 0) || (!P.Config.ShowOtherRecipeProgress && curPage == 1))
                return;

            try
            {
                if (addonPtr == null || !addonPtr->IsVisible)
                    return;

                var n = addonPtr->GetNodeById(39)->GetAsAtkComponentTreeList();
                if (n == null)
                    return;

                // porting-note(api13): the array layout is from game 7.5; the size check keeps a different one from being read past its end.
                var numbers = AtkStage.Instance()->GetNumberArrayData(NumberArrayType.RecipeNote);
                if (numbers == null || numbers->IntArray == null || numbers->Size * sizeof(int) < sizeof(RecipeNoteCategoryNumbers))
                    return;
                var categories = (RecipeNoteCategoryNumbers*)numbers->IntArray;

                RecipeInformation.UpdateCompletedRecipes();
                var job = (Job)AgentRecipeNote.Instance()->SelectedCraftType + 8;
                var filteredList = RecipeInformation.CompletedRecipes.Where(x => x.Key.Job == job).ToDictionary(x => x.Key.DivisionID, x => x.Value);

                // The tree's items are built from the category entries in the same order
                var count = Math.Min((int)n->Items.Count, Math.Min(categories->CategoryCount, RecipeNoteCategoryNumbers.MaxCategories));
                foreach (var (i, renderer) in ShownTreeListRows(n, count))
                {
                    // A heading's entry holds a NotebookDivisionCategory id, not a division
                    if ((AtkComponentTreeListItemType)(categories->CategoryFlags[i] & 0xFF) is AtkComponentTreeListItemType.CollapsibleGroupHeader or AtkComponentTreeListItemType.GroupHeader)
                        continue;

                    if (!filteredList.TryGetValue(categories->CategoryIds[i], out var progress))
                        continue;

                    var textNode = ((AtkComponentListItemRenderer*)renderer)->AtkComponentButton.AtkComponentBase.GetNodeById(4);
                    if (textNode == null || textNode->Type is not NodeType.Text)
                        continue;

                    var label = LuminaSheets.ClientSheet<NotebookDivision>().GetRow(categories->CategoryIds[i]).Name.ToString();
                    if (curPage == 1) // special recipes
                    {
                        label = label.Replace("(", "").Replace(")", "");
                        if (label.Length > 12)
                            label = label.Substring(0, 12) + "...";
                    }

                    if (progress.Completed == progress.Total)
                        textNode->GetAsAtkTextNode()->SetText($"{label} ✓");
                    else
                        textNode->GetAsAtkTextNode()->SetText($"{label} [{progress.Completed}/{progress.Total}]");
                }
            }
            catch (Exception ex)
            {
                ex.Log();
            }
        }

        /// <summary>
        ///     The items a tree list is showing right now, each with the row showing it. Items share rows (the list
        ///     hands its renderers out in turn), so this walks the items the way the list lays them out: from the scroll
        ///     offset down, skipping collapsed groups, stopping past the bottom. A row belongs to the last item placed on it.
        /// </summary>
        private static unsafe List<(int Index, nint Renderer)> ShownTreeListRows(AtkComponentTreeList* list, int count)
        {
            var rowOwners = new Dictionary<nint, int>();
            var listHeight = list->OwnerNode != null ? list->OwnerNode->AtkResNode.Height : 0;
            var y = -TcTreeListItem.ScrollOffset(list);
            var insideCollapsedGroup = false;
            for (var i = 0; i < count; i++)
            {
                var item = (TcTreeListItem*)list->Items[i].Value;
                if (item == null)
                    continue;

                if (insideCollapsedGroup)
                {
                    if ((item->Type & TreeListItemType.LastItemInGroup) != 0)
                        insideCollapsedGroup = false;
                    continue;
                }

                var itemY = y;
                y += item->Height;
                if ((item->Type & TreeListItemType.Group) != 0 && item->State == TreeListItemState.None)
                    insideCollapsedGroup = true;

                if (itemY + item->Height < 0 || item->Renderer == null)
                    continue;

                rowOwners[(nint)item->Renderer] = i;
                if (itemY >= listHeight)
                    break;
            }
            return rowOwners.Select(x => (x.Value, x.Key)).ToList();
        }

        public static RecipeWindowUI Create()
        {
            return new();
        }

        private unsafe void DrawCosmicWindowOptions()
        {
            if (!TryGetAddonByName<AddonRecipeNote>("WKSRecipeNotebook", out var recipeWindow))
            {
                HideCosmicCraftingMenuWindow();
                return;
            }

            if (recipeWindow->UldManager.NodeListCount >= 2 && recipeWindow->GetNodeById(54)->IsVisible())
            {
                var node = recipeWindow->GetNodeById(54);

                ShowCosmicCraftMenuWindow();

                var position = AtkResNodeFunctions.GetNodePosition(node);
                var scale = AtkResNodeFunctions.GetNodeScale(node);
                var size = new Vector2(node->Width, node->Height) * scale;

                if (P.Config.LockMiniMenuR || AtkResNodeFunctions.ResetPosition)
                {
                    if ((AtkResNodeFunctions.ResetPosition && position.X != 0) || P.Config.LockMiniMenuR)
                    {
                        _cosmicCraftMenuWindowUi.ForceMainWindow = true;
                        _cosmicCraftMenuWindowUi.PositionCondition = ImGuiCond.Always;
                        _cosmicCraftMenuWindowUi.Position = new Vector2(position.X + size.X + 7, position.Y + 7);
                        AtkResNodeFunctions.ResetPosition = false;
                    }
                }
                else
                {
                    _cosmicCraftMenuWindowUi.ForceMainWindow = false;
                    _cosmicCraftMenuWindowUi.PositionCondition = ImGuiCond.FirstUseEver;
                    _cosmicCraftMenuWindowUi.Position = new Vector2(position.X + size.X + 7, position.Y + 7);
                }
            }
        }

        private unsafe void DrawSearchReplace()
        {
            if (TryGetAddonByName<AddonRecipeNote>("RecipeNote", out var addon))
            {
                if (!addon->AtkUnitBase.IsVisible)
                {
                    Search = "";
                    return;
                }
                var searchNode = addon->AtkUnitBase.GetNodeById(26);
                var searchLabel = addon->AtkUnitBase.GetNodeById(25);
                if (searchNode == null || searchLabel == null) return;

                if (P.Config.ReplaceSearch)
                {
                    searchLabel->GetAsAtkTextNode()->SetText("Artisan Search");
                }
                else
                {
                    string searchText = LuminaSheets.ClientSheet<Addon>().GetRow(1412).Text.GetText();
                    searchLabel->GetAsAtkTextNode()->SetText(searchText);
                    return;
                }

                var textInput = (AtkComponentTextInput*)searchNode->GetComponent();
                Search = Marshal.PtrToStringAnsi(new IntPtr(textInput->AtkComponentInputBase.EvaluatedString.StringPtr)).Trim();
                ImGui.CalcTextSize(Search);

                var position = AtkResNodeFunctions.GetNodePosition(searchNode);
                var scale = AtkResNodeFunctions.GetNodeScale(searchNode);
                var size = new Vector2(searchNode->Width, searchNode->Height) * scale;

                ImGuiHelpers.ForceNextWindowMainViewport();
                ImGuiHelpers.SetNextWindowPosRelativeMainViewport(new Vector2(position.X, position.Y + size.Y));

                try
                {
                    var compNode = (AtkComponentNode*)searchNode;
                    if (compNode->Component->UldManager.SearchNodeById(18) == null) return;

                    searched = !compNode->Component->UldManager.SearchNodeById(18)->IsVisible();

                    // Typed into the game's own box, so it may be in the client's language or the one Artisan shows
                    bool Matches(Recipe x)
                        => Regex.IsMatch(x.ItemResult.Localized().Name.ToDalamudString().ToString(), Search, RegexOptions.IgnoreCase)
                        || (LuminaSheets.Language != Svc.ClientState.ClientLanguage && Regex.IsMatch(x.ItemResult.Value.Name.ToDalamudString().ToString(), Search, RegexOptions.IgnoreCase));

                    if (Search.Length > 0 && !searched)
                    {
                        if (LuminaSheets.RecipeSheet.Values.Any(Matches))
                        {
                            ImGui.Begin($"###Search{searchNode->NodeId}", ImGuiWindowFlags.NoScrollbar
                                | ImGuiWindowFlags.AlwaysAutoResize | ImGuiWindowFlags.NoNavFocus
                                | ImGuiWindowFlags.AlwaysUseWindowPadding | ImGuiWindowFlags.NoTitleBar | ImGuiWindowFlags.NoSavedSettings);

                            ImGui.AlignTextToFramePadding();
                            ImGui.SetNextItemWidth(size.Length() - 12f);

                            int results = 0;
                            foreach (var recipe in LuminaSheets.RecipeSheet.Values.Where(Matches))
                            {
                                if (results >= 24) continue;
                                var selected = ImGui.Selectable($"{recipe.ItemResult.Localized().Name.ToDalamudString()} ({(Job)recipe.CraftType.RowId + 8})###{recipe.RowId}");
                                if (selected)
                                {
                                    var orid = Operations.GetSelectedRecipeEntry();
                                    if (orid == null || orid->RecipeId != recipe.RowId)
                                    {
                                        AgentRecipeNote.Instance()->OpenRecipeByRecipeId(recipe.RowId);
                                    }

                                    searched = true;
                                }
                                results++;
                            }
                            ImGui.End();
                        }
                    }
                }
                catch (Exception ex)
                {
                    if (ex is not RegexParseException)
                        ex.Log();
                }
            }
        }

        internal static unsafe void CreateGCListAgent(AtkUnitBase* atkUnitBase, bool withSubcrafts, bool boostedCraftsOnly)
        {
            CreateGCList(atkUnitBase, withSubcrafts, boostedCraftsOnly, 425, 432, -40, -360, -400);
        }

        private static uint TextureIdToJob(int textureId)
        {
            return textureId switch
            {
                62008 => 8,
                62009 => 9,
                62010 => 10,
                62011 => 11,
                62012 => 12,
                62013 => 13,
                62014 => 14,
                62015 => 15,
                _ => 0
            };
        }

        internal static unsafe void CreateGCList(AtkUnitBase* atkUnitBase, bool withSubcrafts, bool boostedCraftOnly)
        {
            CreateGCList(atkUnitBase, withSubcrafts, boostedCraftOnly, 233, 240, 16, 8, 40);
        }

        private static unsafe void CreateGCList(AtkUnitBase* atkUnitBase, bool withSubcrafts, bool boostedCraftOnly, int firstIndex, int lastIndex, int requestedOffset, int jobOffset, int starredOffset)
        {
            var craftingList = new NewCraftingList
            {
                Name = $"GC Supply List ({DateTime.Now.ToShortDateString()})"
            };

            for (int i = firstIndex; i <= lastIndex; i++)
            {
                if (atkUnitBase->AtkValues[i].Type == 0)
                    continue;

                var itemId = atkUnitBase->AtkValues[i].Int;
                var requested = atkUnitBase->AtkValues[i + requestedOffset].Int;
                var job = TextureIdToJob(atkUnitBase->AtkValues[i + jobOffset].Int);
                var starred = atkUnitBase->AtkValues[i + starredOffset].Byte == 1;

                if (boostedCraftOnly && !starred)
                    continue;

                if (!LuminaSheets.RecipeSheet.Values.TryGetFirst(x => x.ItemResult.RowId == itemId && x.CraftType.RowId + 8 == job, out var recipe))
                    continue;

                var timesToAdd = requested / recipe.AmountResult;
                if (withSubcrafts)
                    CraftingListUI.AddAllSubcrafts(recipe, craftingList, timesToAdd);

                var existingRecipe = craftingList.Recipes.FirstOrDefault(x => x.ID == recipe.RowId);
                if (existingRecipe != null)
                    existingRecipe.Quantity = timesToAdd;
                else
                    craftingList.Recipes.Add(new() { Quantity = timesToAdd, ID = recipe.RowId });
            }

            craftingList.SetID();
            craftingList.Save(true);
            Notify.Success(CraftingStrings.CraftingListCreated);
        }

        internal static unsafe void CreateWorkshopPhaseList(AtkUnitBase* addonPtr, bool includePrecrafts)
        {
            var itemName1 = addonPtr->GetTextNodeById(4)->NodeText.GetText();
            var itemName2 = addonPtr->GetTextNodeById(6)->NodeText.GetText();
            // These names are matched against the game's own window text, so they must be in the client's language rather than Artisan's.
            var clientItems = LuminaSheets.ClientSheet<Lumina.Excel.Sheets.Item>();
            var clientPartTypes = LuminaSheets.ClientSheet<Lumina.Excel.Sheets.CompanyCraftType>();
            var project = LuminaSheets.WorkshopSequenceSheet.Values.FirstOrDefault(x => clientItems.GetRowOrDefault(x.ResultItem.RowId)?.Name.GetText() is { } resultName && (resultName == itemName1 || resultName == itemName2));
            if (project.RowId == 0)
                return;

            var phaseNum = Convert.ToInt32(addonPtr->GetTextNodeById(16)->NodeText.ToString().First().ToString());
            var matchingParts = project.CompanyCraftPart.Where(x => x.RowId > 0).ToArray();
            var hasSinglePart = matchingParts.Length == 1;
            var partStep = hasSinglePart ? string.Empty : addonPtr->GetTextNodeById(13)->NodeText.GetText().Split(":").Last();
            var matchingPart = hasSinglePart
                ? matchingParts[0]
                : matchingParts.FirstOrDefault(x => clientPartTypes.GetRowOrDefault(x.Value.CompanyCraftType.RowId)?.Name.GetText() == partStep);
            if (matchingPart.RowId == 0)
                return;

            var part = matchingPart.Value;
            var phase = part.CompanyCraftProcess[phaseNum - 1];
            FCWorkshopUI.CreatePhaseList(phase.Value!, part.CompanyCraftType.Localized().Name.GetText(), phaseNum, includePrecrafts, null, project);
            Notify.Success(CommonStrings.FCWorkshopListCreated);
        }

        public override void PreDraw() => Theme.PushForWindow();

        public override void PostDraw() => Theme.PopForWindow();

        public override void OnClose()
        {
            HideCraftingMenuWindow();
            HideCosmicCraftingMenuWindow();

            base.OnClose();
        }




        public static unsafe void DrawOptions()
        {
            if (!TryGetAddonByName<AddonRecipeNote>("RecipeNote", out var recipeWindow))
            {
                HideCraftingMenuWindow();
                return;
            }

            if (recipeWindow->UldManager.NodeListCount > 1)
            {
                if (recipeWindow->GetNodeById(109)->IsVisible())//1
                {
                    var node = recipeWindow->GetNodeById(109);
                    ShowCraftMenuWindow();

                    var position = AtkResNodeFunctions.GetNodePosition(node);
                    var scale = AtkResNodeFunctions.GetNodeScale(node);
                    var size = new Vector2(node->Width, node->Height) * scale;

                    if (P.Config.LockMiniMenuR || AtkResNodeFunctions.ResetPosition)
                    {
                        if ((AtkResNodeFunctions.ResetPosition && position.X != 0) || P.Config.LockMiniMenuR)
                        {
                            _craftMenuWindowUi.ForceMainWindow = true;
                            _craftMenuWindowUi.PositionCondition = ImGuiCond.Always;
                            _craftMenuWindowUi.Position = new Vector2(position.X + size.X + 7, position.Y + 7);
                            AtkResNodeFunctions.ResetPosition = false;
                        }
                    }
                    else
                    {
                        _craftMenuWindowUi.ForceMainWindow = false;
                        _craftMenuWindowUi.PositionCondition = ImGuiCond.FirstUseEver;
                        _craftMenuWindowUi.Position = new Vector2(position.X + size.X + 7, position.Y + 7);
                    }
                }
            }

        }

        private static void ShowCraftMenuWindow()
        {
            _craftMenuWindowUi.Flags = GetWindowFlags();
            _craftMenuWindowUi.IsOpen = true;
        }

        public static CraftMenuWindowUI AddCraftMenuWindow()
        {
            _craftMenuWindowUi = new CraftMenuWindowUI("Artisan Crafting Window###CraftMenuWindow", GetWindowFlags());
            return _craftMenuWindowUi;
        }

        private static void HideCraftingMenuWindow()
        {
            if (_craftMenuWindowUi == null)
            {
                return;
            }

            _craftMenuWindowUi.IsOpen = false;
        }

        private static void ShowCosmicCraftMenuWindow()
        {
            _cosmicCraftMenuWindowUi.Flags = GetWindowFlags();
            _cosmicCraftMenuWindowUi.IsOpen = true;
        }

        public static CraftMenuWindowUI AddCosmicCraftMenuWindow()
        {
            _cosmicCraftMenuWindowUi = new CraftMenuWindowUI("Artisan Crafting Window###CosmicCraftMenuWindow", GetWindowFlags());
            return _cosmicCraftMenuWindowUi;
        }

        private static void HideCosmicCraftingMenuWindow()
        {
            if (_cosmicCraftMenuWindowUi == null)
            {
                return;
            }

            _cosmicCraftMenuWindowUi.IsOpen = false;
        }

        private static ImGuiWindowFlags GetWindowFlags()
        {
            var flags = ImGuiWindowFlags.NoScrollbar | ImGuiWindowFlags.AlwaysAutoResize | ImGuiWindowFlags.AlwaysUseWindowPadding;
            if (P.Config.PinMiniMenu)
                flags |= ImGuiWindowFlags.NoMove;

            return flags;
        }
    }

    /// <summary>The Crafting Log's category tree entries, as AgentRecipeNote fills the RecipeNote number array for the addon.</summary>
    [StructLayout(LayoutKind.Explicit)]
    internal unsafe struct RecipeNoteCategoryNumbers
    {
        public const int MaxCategories = 65;

        [FieldOffset(0x14)] public int CategoryCount;
        /// <summary>NotebookDivision row id, or a NotebookDivisionCategory id on a group heading.</summary>
        [FieldOffset(0x1C)] public fixed uint CategoryIds[MaxCategories];
        /// <summary>The low byte is the entry's tree item type.</summary>
        [FieldOffset(0x120)] public fixed uint CategoryFlags[MaxCategories];
    }
}
