using Artisan.Autocraft;
using Artisan.CraftingLists;
using Artisan.GameInterop;
using Artisan.GameData;
using Artisan.GameData.Character;
using Artisan.UI;
using Dalamud.Bindings.ImGui;
using Dalamud.Interface.Utility.Raii;
using Dalamud.Interface.Windowing;
using ECommons;
using ECommons.DalamudServices;
using ECommons.ExcelServices;
using ECommons.ImGuiMethods;
using FFXIVClientStructs.FFXIV.Client.UI;
using FFXIVClientStructs.FFXIV.Client.UI.Agent;
using FFXIVClientStructs.FFXIV.Component.GUI;
using Lumina.Excel.Sheets;
using OtterGui.Extensions;
using System;
using System.Linq;
using System.Numerics;
using System.Runtime.InteropServices;
using System.Text.RegularExpressions;
using TerraFX.Interop.Windows;
using static ECommons.GenericHelpers;

namespace Artisan.UI
{
    // porting-note(api13): CS 6966 does not name these AtkComponentTreeListItem / AtkComponentList fields. Offsets from CS 9653:
    // both structs have the same size there (0x48 / 0x1B0) and every field named in both versions is at the same offset.
    [System.Runtime.InteropServices.StructLayout(System.Runtime.InteropServices.LayoutKind.Explicit, Size = 0x48)]
    internal unsafe struct TcTreeListItem
    {
        [System.Runtime.InteropServices.FieldOffset(0x30)] public AtkComponentListItemRenderer* Renderer;
        [System.Runtime.InteropServices.FieldOffset(0x40)] public ushort Height;
        [System.Runtime.InteropServices.FieldOffset(0x42)] public TreeListItemState State;
        [System.Runtime.InteropServices.FieldOffset(0x43)] public TreeListItemType Type;

        public static int ScrollOffset(AtkComponentTreeList* list) => *(int*)((byte*)list + 0x12C);
    }

    [Flags]
    internal enum TreeListItemType : byte { None = 0, LastItemInGroup = 1, Group = 2, SectionHeader = 4 }

    internal enum TreeListItemState : byte { None = 0, Expanded = 1 }

    // TC-only (api13): upstream moved these overlays to KamiToolKit native nodes (UI/Native/*, Compile-Removed on
    // TC -- W-tool-KamiToolKit-NodeBase). Without them the Recipe Log loses its Craft-X row and the GC supply /
    // workshop "Create Crafting List" buttons. These are TC's previous ImGui implementations, carried forward from
    // TC HEAD 783f76e4 (incl. the TC 7.20 NodeList[19] supply-window anchor).
    internal partial class RecipeWindowUI
    {
            private unsafe void DrawCosmicEnduranceCounter()
            {
                if (Endurance.RecipeID == 0)
                    return;

                var recipeWindow = Svc.GameGui.GetAddonByName("WKSRecipeNotebook", 1);
                if (recipeWindow == IntPtr.Zero)
                    return;

                var addonPtr = (AtkUnitBase*)recipeWindow.Address;
                if (addonPtr == null)
                    return;

                if (addonPtr->UldManager.NodeListCount >= 5)
                {
                    //var node = addonPtr->UldManager.NodeList[1]->GetAsAtkComponentNode()->Component->UldManager.NodeList[4];
                    var node = addonPtr->GetNodeById(50);

                    var position = AtkResNodeFunctions.GetNodePosition(node);
                    var scale = AtkResNodeFunctions.GetNodeScale(node);
                    var size = new Vector2(node->Width, node->Height) * scale;
                    //position += ImGuiHelpers.MainViewport.Pos;
                    ImGui.CalcTextSize("Craft X Times:");
                    var craftableCount = addonPtr->GetNodeById(34)->GetAsAtkTextNode()->NodeText.ToString() == "" ? 0 : Convert.ToInt32(addonPtr->GetNodeById(34)->GetAsAtkTextNode()->NodeText.ToString().GetNumbers());

                    if (craftableCount == 0) return;

                    ImGuiHelpers.ForceNextWindowMainViewport();
                    ImGuiHelpers.SetNextWindowPosRelativeMainViewport(new Vector2(position.X - 300f.Scale(), position.Y + 10f.Scale()));

                    //Svc.Log.Debug($"Length: {size.Length()}, Width: {node->Width}, Scale: {scale.Y}");

                    DrawCounter(node, scale, craftableCount);
                }

            }

            private unsafe void DrawSupplyMissionOverlay()
            {
                if (TryGetAddonByName<AddonGrandCompanySupplyList>("GrandCompanySupplyList", out var addon))
                {
                    try
                    {
                        var subcontext = (AtkUnitBase*)Svc.GameGui.GetAddonByName("ContextMenu").Address;
                        if (subcontext != null && subcontext->IsVisible)
                            return;

                        if (addon->SupplyRadioButton is null)
                            return;

                        if (addon->SupplyRadioButton->UldManager.NodeList[1] != null && addon->SupplyRadioButton->UldManager.NodeList[1]->IsVisible())
                            return;

                        var timerWindow = Svc.GameGui.GetAddonByName("GrandCompanySupplyList");
                        if (timerWindow == IntPtr.Zero)
                            return;

                        var atkUnitBase = (AtkUnitBase*)timerWindow.Address;
                        // TODO(api13): upstream anchors on GetNodeById(27) and HIDES it
                        // (node->ToggleVisibility(false)) so its buttons can take that node's place. Node
                        // ids differ on TC game 7.20 -- 27 is the supply window's background panel here, so
                        // hiding it every frame made the whole GrandCompanySupplyList render without its
                        // frame (looked "semi-transparent", reported 2026-08-15). Reverted to TC_ok's
                        // known-good anchor: NodeList[19], read-only, never mutates a game node.
                        var node = atkUnitBase->UldManager.NodeList[19];

                        if (!node->IsVisible())
                            return;

                        var position = AtkResNodeFunctions.GetNodePosition(node);
                        var scale = AtkResNodeFunctions.GetNodeScale(node);
                        var size = new Vector2(node->Width, node->Height) * scale;
                        var textSize = ImGui.CalcTextSize("Create Crafting List");

                        ImGuiHelpers.ForceNextWindowMainViewport();
                        ImGuiHelpers.SetNextWindowPosRelativeMainViewport(new Vector2(position.X, position.Y + (textSize.Y * scale.Y) + (14f * scale.Y)));

                        ImGui.PushStyleColor(ImGuiCol.WindowBg, 0);
                        ImGui.PushStyleVar(ImGuiStyleVar.FrameRounding, 0f);
                        ImGui.PushStyleVar(ImGuiStyleVar.FramePadding, new Vector2(0f, 2f * scale.Y));
                        ImGui.PushStyleVar(ImGuiStyleVar.WindowPadding, new Vector2(3f * scale.X, 3f * scale.Y));
                        ImGui.PushStyleVar(ImGuiStyleVar.WindowMinSize, new Vector2(0f, 0f));
                        ImGui.PushStyleVar(ImGuiStyleVar.WindowBorderSize, 0f);

                        ImGui.Begin($"###SupplyTimerWindow", ImGuiWindowFlags.NoNavFocus | ImGuiWindowFlags.AlwaysUseWindowPadding | ImGuiWindowFlags.NoTitleBar | ImGuiWindowFlags.NoSavedSettings
                            | ImGuiWindowFlags.AlwaysAutoResize);

                        if (ImGui.GetIO().KeyShift)
                        {
                            if (ImGui.Button($"Create Crafting List (Star only)", new Vector2(size.X / 2, 0)))
                            {
                                CreateGCListAgent(atkUnitBase, false, true);
                                P.PluginUi.IsOpen = true;
                                P.PluginUi.OpenWindow = OpenWindow.Lists;
                            }
                            ImGui.SameLine();
                            if (ImGui.Button($"Create Crafting List (with subcrafts) (Star only)", new Vector2(size.X / 2, 0)))
                            {
                                CreateGCListAgent(atkUnitBase, true, true);
                                P.PluginUi.IsOpen = true;
                                P.PluginUi.OpenWindow = OpenWindow.Lists;
                            }
                        }
                        else
                        {
                            if (ImGui.Button($"Create Crafting List", new Vector2(size.X / 2, 0)))
                            {
                                CreateGCListAgent(atkUnitBase, false, false);
                                P.PluginUi.IsOpen = true;
                                P.PluginUi.OpenWindow = OpenWindow.Lists;
                            }
                            ImGui.SameLine();
                            if (ImGui.Button($"Create Crafting List (with subcrafts)", new Vector2(size.X / 2, 0)))
                            {
                                CreateGCListAgent(atkUnitBase, true, false);
                                P.PluginUi.IsOpen = true;
                                P.PluginUi.OpenWindow = OpenWindow.Lists;
                            }
                        }
                        ImGui.End();
                        ImGui.PopStyleVar(5);
                        ImGui.PopStyleColor();


                    }
                    catch (Exception ex)
                    {
                        ex.Log();
                    }
                }
                else
                {
                    try
                    {
                        var subcontext = (AtkUnitBase*)Svc.GameGui.GetAddonByName("AddonContextSub").Address;

                        if (subcontext != null && subcontext->IsVisible)
                            return;

                        subcontext = (AtkUnitBase*)Svc.GameGui.GetAddonByName("ContextMenu").Address;
                        if (subcontext != null && subcontext->IsVisible)
                            return;

                        var timerWindow = Svc.GameGui.GetAddonByName("ContentsInfoDetail");
                        if (timerWindow == IntPtr.Zero)
                            return;

                        var atkUnitBase = (AtkUnitBase*)timerWindow.Address;

                        if (atkUnitBase->AtkValues[233].Type != FFXIVClientStructs.FFXIV.Component.GUI.ValueType.Int)
                            return;

                        var node = atkUnitBase->GetNodeById(15);//->UldManager.NodeList[97];

                        if (!node->IsVisible())
                            return;

                        var position = AtkResNodeFunctions.GetNodePosition(node);
                        var scale = AtkResNodeFunctions.GetNodeScale(node);
                        var size = new Vector2(node->Width, node->Height) * scale;

                        var textSize = ImGui.CalcTextSize("Create Crafting List");

                        ImGuiHelpers.ForceNextWindowMainViewport();
                        ImGuiHelpers.SetNextWindowPosRelativeMainViewport(new Vector2(position.X, position.Y - (textSize.Y * scale.Y) - (5f * scale.Y)));

                        ImGui.PushStyleColor(ImGuiCol.WindowBg, 0);
                        ImGui.PushStyleVar(ImGuiStyleVar.FrameRounding, 0f);
                        ImGui.PushStyleVar(ImGuiStyleVar.FramePadding, new Vector2(0f, 2f * scale.Y));
                        ImGui.PushStyleVar(ImGuiStyleVar.WindowPadding, new Vector2(3f * scale.X, 3f * scale.Y));
                        ImGui.PushStyleVar(ImGuiStyleVar.WindowMinSize, new Vector2(0f, 0f));
                        ImGui.PushStyleVar(ImGuiStyleVar.WindowBorderSize, 0f);

                        ImGui.Begin($"###SupplyTimerWindow", ImGuiWindowFlags.NoNavFocus | ImGuiWindowFlags.AlwaysUseWindowPadding | ImGuiWindowFlags.NoTitleBar | ImGuiWindowFlags.NoSavedSettings
                            | ImGuiWindowFlags.AlwaysAutoResize);

                        if (ImGui.GetIO().KeyShift)
                        {
                            if (ImGui.Button($"Create Crafting List (Star only)", new Vector2(size.X / 2, 0)))
                            {
                                CreateGCList(atkUnitBase, false, true);
                                P.PluginUi.IsOpen = true;
                                P.PluginUi.OpenWindow = OpenWindow.Lists;
                            }
                            var s = ImGui.GetItemRectSize();
                            ImGui.SameLine();
                            var oldScale = ImGui.GetIO().FontGlobalScale;
                            ImGui.GetIO().FontGlobalScale = 0.80f * scale.X;
                            using (ImRaii.PushFont(ImGui.GetFont()))
                            {
                                if (ImGui.Button($"Create Crafting List (with subcrafts) (Star only)", new Vector2(size.X / 2, s.Y)))
                                {
                                    CreateGCList(atkUnitBase, true, true);
                                    P.PluginUi.IsOpen = true;
                                    P.PluginUi.OpenWindow = OpenWindow.Lists;
                                }
                            }
                            ImGui.GetIO().FontGlobalScale = oldScale;
                        }
                        else
                        {
                            if (ImGui.Button($"Create Crafting List", new Vector2(size.X / 2, 0)))
                            {
                                CreateGCList(atkUnitBase, false, false);
                                P.PluginUi.IsOpen = true;
                                P.PluginUi.OpenWindow = OpenWindow.Lists;
                            }
                            ImGui.SameLine();
                            if (ImGui.Button($"Create Crafting List (with subcrafts)", new Vector2(size.X / 2, 0)))
                            {
                                CreateGCList(atkUnitBase, true, false);
                                P.PluginUi.IsOpen = true;
                                P.PluginUi.OpenWindow = OpenWindow.Lists;
                            }
                        }

                        ImGui.End();
                        ImGui.PopStyleVar(5);
                        ImGui.PopStyleColor();


                    }
                    catch (Exception ex)
                    {
                        ex.Log();
                    }
                }
            }

            private unsafe void DrawWorkshopOverlay()
            {
                try
                {
                    var subWindow = Svc.GameGui.GetAddonByName("SubmarinePartsMenu", 1);
                    if (subWindow == IntPtr.Zero)
                        return;

                    var addonPtr = (AtkUnitBase*)subWindow.Address;
                    if (addonPtr == null)
                        return;

                    if (addonPtr->UldManager.NodeListCount < 38)
                        return;

                    var node = addonPtr->UldManager.NodeList[2];

                    if (!node->IsVisible())
                        return;

                    var position = AtkResNodeFunctions.GetNodePosition(node);
                    var scale = AtkResNodeFunctions.GetNodeScale(node);
                    var size = new Vector2(node->Width, node->Height) * scale;
                    var textSize = ImGui.CalcTextSize("Create crafting list for this phase");

                    ImGuiHelpers.ForceNextWindowMainViewport();
                    ImGuiHelpers.SetNextWindowPosRelativeMainViewport(new Vector2(position.X + (4f * scale.X), position.Y + size.Y - textSize.Y - (34f * scale.Y)));

                    ImGui.PushStyleColor(ImGuiCol.WindowBg, 0);
                    float oldSize = ImGui.GetFont().Scale;
                    ImGui.GetFont().Scale *= scale.X;
                    ImGui.PushFont(ImGui.GetFont());
                    ImGui.PushStyleVar(ImGuiStyleVar.FrameRounding, 0f);
                    ImGui.PushStyleVar(ImGuiStyleVar.FramePadding, new Vector2(10f, 5f));
                    ImGui.PushStyleVar(ImGuiStyleVar.WindowPadding, new Vector2(3f, 3f));
                    ImGui.PushStyleVar(ImGuiStyleVar.WindowMinSize, new Vector2(0f, 0f));
                    ImGui.PushStyleVar(ImGuiStyleVar.WindowBorderSize, 0f);
                    ImGui.Begin($"###WorkshopButton{node->NodeId}", ImGuiWindowFlags.NoScrollbar
                        | ImGuiWindowFlags.AlwaysAutoResize | ImGuiWindowFlags.NoNavFocus
                        | ImGuiWindowFlags.AlwaysUseWindowPadding | ImGuiWindowFlags.NoTitleBar | ImGuiWindowFlags.NoSavedSettings);



                    void getNodes(out AtkTextNode* itemNameNode1, out AtkTextNode* itemNameNode2, out AtkTextNode* phaseProgress, out AtkTextNode* currentPartNode)
                    {
                        itemNameNode1 = addonPtr->GetTextNodeById(4);//UldManager.NodeList[37]->GetAsAtkTextNode();
                        itemNameNode2 = addonPtr->GetTextNodeById(6);//UldManager.NodeList[37]->GetAsAtkTextNode();
                        phaseProgress = addonPtr->GetTextNodeById(16);//->UldManager.NodeList[26]->GetAsAtkTextNode();
                        currentPartNode = addonPtr->GetTextNodeById(13);//UldManager.NodeList[28]->GetAsAtkTextNode();
                    }
                    if (ImGui.Button("Create crafting list for this phase"))
                    {
                        getNodes(out AtkTextNode* itemNameNode1, out AtkTextNode* itemNameNode2, out AtkTextNode* phaseProgress, out AtkTextNode* currentPartNode);
                        var i1 = itemNameNode1->NodeText.GetText();
                        var i2 = itemNameNode2->NodeText.GetText();
                        if (LuminaSheets.WorkshopSequenceSheet.Values.Any(x => x.ResultItem.Value.Name.GetText() == i1 || x.ResultItem.Value.Name.GetText() == i2))
                        {
                            var project = LuminaSheets.WorkshopSequenceSheet.Values.First(x => x.ResultItem.Value.Name.GetText() == i1 || x.ResultItem.Value.Name.GetText() == i2);
                            var phaseNum = Convert.ToInt32(phaseProgress->NodeText.ToString().First().ToString());

                            if (project.CompanyCraftPart.Count(x => x.RowId > 0) == 1)
                            {
                                var part = project.CompanyCraftPart.First(x => x.RowId > 0).Value;
                                var phase = part.CompanyCraftProcess[phaseNum - 1];

                                FCWorkshopUI.CreatePhaseList(phase.Value!, part.CompanyCraftType.Value.Name.GetText(), phaseNum, false, null, project);
                                Notify.Success("FC Workshop List Created");
                            }
                            else
                            {
                                string partStep = currentPartNode->NodeText.GetText().Split(":").Last();

                                if (project.CompanyCraftPart.Any(x => x.Value.CompanyCraftType.Value.Name.GetText() == partStep))
                                {
                                    var part = project.CompanyCraftPart.First(x => x.Value.CompanyCraftType.Value.Name.GetText() == partStep).Value;
                                    var phase = part.CompanyCraftProcess[phaseNum - 1];

                                    FCWorkshopUI.CreatePhaseList(phase.Value!, part.CompanyCraftType.Value.Name.GetText(), phaseNum, false, null, project);
                                    Notify.Success("FC Workshop List Created");
                                }
                            }
                        }
                    }

                    if (ImGui.Button("Create crafting list for this phase (including precrafts)"))
                    {
                        getNodes(out AtkTextNode* itemNameNode1, out AtkTextNode* itemNameNode2, out AtkTextNode* phaseProgress, out AtkTextNode* currentPartNode);
                        var i1 = itemNameNode1->NodeText.GetText();
                        var i2 = itemNameNode2->NodeText.GetText();
                        if (LuminaSheets.WorkshopSequenceSheet.Values.Any(x => x.ResultItem.Value.Name.GetText() == i1 || x.ResultItem.Value.Name.GetText() == i2))
                        {
                            var project = LuminaSheets.WorkshopSequenceSheet.Values.First(x => x.ResultItem.Value.Name.GetText() == i1 || x.ResultItem.Value.Name.GetText() == i2);
                            var phaseNum = Convert.ToInt32(phaseProgress->NodeText.ToString().First().ToString());

                            if (project.CompanyCraftPart.Count(x => x.RowId > 0) == 1)
                            {
                                var part = project.CompanyCraftPart.First(x => x.RowId > 0).Value;
                                var phase = part.CompanyCraftProcess[phaseNum - 1];

                                FCWorkshopUI.CreatePhaseList(phase.Value!, part.CompanyCraftType.Value.Name.GetText(), phaseNum, true, null, project);
                                Notify.Success("FC Workshop List Created");
                            }
                            else
                            {
                                string partStep = currentPartNode->NodeText.GetText().Split(":").Last();

                                if (project.CompanyCraftPart.Any(x => x.Value.CompanyCraftType.Value.Name.GetText() == partStep))
                                {
                                    var part = project.CompanyCraftPart.First(x => x.Value.CompanyCraftType.Value.Name.GetText() == partStep).Value;
                                    var phase = part.CompanyCraftProcess[phaseNum - 1];

                                    FCWorkshopUI.CreatePhaseList(phase.Value!, part.CompanyCraftType.Value.Name.GetText(), phaseNum, true, null, project);
                                    Notify.Success("FC Workshop List Created");
                                }
                            }
                        }
                    }

                    ImGui.End();
                    ImGui.PopStyleVar(5);
                    ImGui.GetFont().Scale = oldSize;
                    ImGui.PopFont();
                    ImGui.PopStyleColor();

                }
                catch { }
            }

            internal static unsafe void DrawEnduranceCounter()
            {
                if (Endurance.RecipeID == 0)
                    return;

                var recipeWindow = Svc.GameGui.GetAddonByName("RecipeNote", 1);
                if (recipeWindow == IntPtr.Zero)
                    return;

                var addonPtr = (AtkUnitBase*)recipeWindow.Address;
                if (addonPtr == null)
                    return;

                if (addonPtr->UldManager.NodeListCount >= 5)
                {
                    //var node = addonPtr->UldManager.NodeList[1]->GetAsAtkComponentNode()->Component->UldManager.NodeList[4];
                    var node = addonPtr->GetNodeById(103);// UldManager.NodeList[8];
                    var textNode = addonPtr->GetTextNodeById(78);
                    if (node is null || textNode is null)
                    {
                        // TODO(api13): these ids come from the international 7.5x RecipeNote uld. TC_ok's
                        // known-good pre-native-button code used UldManager.NodeList[8] / NodeList[35]
                        // (TC_ok/Artisan/Artisan/UI/RecipeWindowUI.cs:882,890). If this fires on TC 7.20,
                        // switch to those. Upstream dereferenced both without a null check.
                        Svc.Log.Debug("[Artisan/TC] RecipeNote craft-all anchor node missing (103/78)");
                        return;
                    }

                    var position = AtkResNodeFunctions.GetNodePosition(node);
                    var scale = AtkResNodeFunctions.GetNodeScale(node);
                    var size = new Vector2(node->Width, node->Height) * scale;
                    //position += ImGuiHelpers.MainViewport.Pos;
                    ImGui.CalcTextSize("Craft X Times:");
                    var text = textNode->NodeText.ToString();
                    var craftableCount = text == "" ? 0 : Convert.ToInt32(text.GetNumbers());

                    if (craftableCount == 0) return;

                    ImGuiHelpers.ForceNextWindowMainViewport();
                    ImGuiHelpers.SetNextWindowPosRelativeMainViewport(new Vector2(position.X + (4f * scale.X) - 40f, position.Y - 16f - (17f * scale.Y)));

                    //Svc.Log.Debug($"Length: {size.Length()}, Width: {node->Width}, Scale: {scale.Y}");

                    DrawCounter(node, scale, craftableCount);
                }
            }

            private static unsafe void DrawCounter(AtkResNode* node, Vector2 scale, int craftableCount)
            {
                ImGui.PushStyleColor(ImGuiCol.WindowBg, 0);
                ImGui.PushStyleVar(ImGuiStyleVar.FrameRounding, 0f);
                ImGui.PushStyleVar(ImGuiStyleVar.FramePadding, new Vector2(5f, 2.5f));
                ImGui.PushStyleVar(ImGuiStyleVar.WindowPadding, new Vector2(3f, 3f));
                ImGui.PushStyleVar(ImGuiStyleVar.WindowMinSize, new Vector2(0f, 0f));
                ImGui.PushStyleVar(ImGuiStyleVar.WindowBorderSize, 0f);

                ImGui.Begin($"###Repeat{node->NodeId}", ImGuiWindowFlags.NoScrollbar
                    | ImGuiWindowFlags.AlwaysAutoResize | ImGuiWindowFlags.NoNavFocus
                    | ImGuiWindowFlags.AlwaysUseWindowPadding | ImGuiWindowFlags.NoTitleBar | ImGuiWindowFlags.NoSavedSettings);

                var oldScale = ImGui.GetIO().FontGlobalScale;
                ImGui.GetIO().FontGlobalScale = 1f * scale.X;
                using (ImRaii.PushFont(ImGui.GetFont()))
                {
                    ImGui.AlignTextToFramePadding();
                    ImGui.Text("Craft X Times:");
                    ImGui.SameLine();
                    ImGui.PushItemWidth(110f * scale.X);
                    if (ImGui.InputInt($"###TimesRepeat{node->NodeId}", ref P.Config.CraftX, step: 1, stepFast: 1))
                    {
                        if (P.Config.CraftX < 0)
                            P.Config.CraftX = 0;

                        if (P.Config.CraftX > craftableCount)
                            P.Config.CraftX = craftableCount;

                    }
                    ImGui.SameLine();
                    if (P.Config.CraftX > 0)
                    {
                        if (ImGui.Button($"Craft {P.Config.CraftX}"))
                        {
                            P.Config.CraftingX = true;
                            Endurance.ToggleEndurance(true);
                        }
                    }
                    else
                    {
                        if (ImGui.Button($"Craft All ({craftableCount})"))
                        {
                            P.Config.CraftX = craftableCount;
                            P.Config.CraftingX = true;
                            Endurance.ToggleEndurance(true);
                        }
                    }

                    ImGui.GetIO().FontGlobalScale = oldScale;
                }

                ImGui.End();
                ImGui.PopStyleVar(5);
                ImGui.PopStyleColor();
            }
    }
}
