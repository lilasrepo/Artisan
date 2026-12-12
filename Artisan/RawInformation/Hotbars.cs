using Artisan.CraftingLogic;
using Artisan.GameInterop;
using Artisan.RawInformation.Character;
using FFXIVClientStructs.FFXIV.Client.System.Framework;
using ECommons.DalamudServices;
using FFXIVClientStructs.FFXIV.Component.GUI;
using System;
using static FFXIVClientStructs.FFXIV.Client.UI.Misc.RaptureHotbarModule;

namespace Artisan.RawInformation
{
    internal class Hotbars : AtkResNodeFunctions, IDisposable
    {
        private static Skills[] HotBarSkills = new Skills[10 * 12];

        public void Dispose()
        {

        }

        public unsafe Hotbars()
        {
            PopulateHotbarDict();
        }

        public static unsafe void PopulateHotbarDict()
        {
            var raptureHotbarModule = Framework.Instance()->GetUIModule()->GetRaptureHotbarModule();
            int index = 0;
            foreach (ref var hotbar in raptureHotbarModule->Hotbars.Slice(0, 10))
            {
                foreach (ref var slot in hotbar.Slots.Slice(0, 12))
                {
                    HotBarSkills[index++] = slot.CommandType is HotbarSlotType.Action or HotbarSlotType.CraftAction ? SkillActionMap.ActionToSkill(slot.CommandId) : Skills.None;
                }
            }
        }

        /// <summary>
        ///     Lights the hotbar slots holding the recommended action. Call every frame it should show: the
        ///     highlight is part of the game's hotbar (see <see cref="UI.KTK.NativeActionHighlight"/>) and goes
        ///     out by itself shortly after the calls stop.
        /// </summary>
        internal unsafe static void MakeButtonsGlow(Skills rec)
        {
            if (rec == Skills.None || Crafting.CurCraft == null) return;

            if (!Simulator.CanUseAction(Crafting.CurCraft, Crafting.CurStep!, CraftingProcessor.NextRec.Action))
                return;

            // TODO(api13): upstream drives the glow through the KamiToolKit NativeActionHighlight node
            // (Compile-Removed on TC); keep TC's previous ImGui outline over the hotbar slot instead.
            PopulateHotbarDict();
            for (int i = 0; i < HotBarSkills.Length; ++i)
                if (HotBarSkills[i] == rec)
                    MakeButtonGlow(i);
        }

        private static unsafe AtkUnitBase* HotBarRef { get; set; } = null;
        private static unsafe AtkResNode* HotBarSlotRef { get; set; } = null;

        public unsafe static void MakeButtonGlow(int index)
        {
            var hotbar = index / 12;
            var relativeLocation = index % 12;

            HotBarRef = hotbar == 0
                ? (AtkUnitBase*)Svc.GameGui.GetAddonByName($"_ActionBar", 1).Address
                : (AtkUnitBase*)Svc.GameGui.GetAddonByName($"_ActionBar0{hotbar}", 1).Address;
            if (HotBarRef != null)
                HotBarSlotRef = HotBarRef->GetNodeById((uint)relativeLocation + 8);

            if (HotBarRef != null && HotBarSlotRef != null && HotBarRef->IsVisible)
                DrawOutline(HotBarSlotRef);
        }
    }
}
