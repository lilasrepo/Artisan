using ECommons.DalamudServices;
using FFXIVClientStructs.FFXIV.Component.GUI;
using System.Collections.Generic;

namespace Artisan.GameInterop;

/// <summary>Hides the game's synthesis and quick synthesis windows while crafting, since Artisan's own window shows the same state.</summary>
internal static unsafe class SynthesisWindowHider
{
    private static readonly string[] HiddenAddonNames = ["Synthesis", "SynthesisSimple"];
    private static readonly HashSet<string> hiddenAddons = [];

    public static void Update()
    {
        foreach (var addonName in HiddenAddonNames)
            UpdateAddon(addonName);
    }

    private static void UpdateAddon(string addonName)
    {
        var addon = (AtkUnitBase*)Svc.GameGui.GetAddonByName(addonName).Address;
        if (addon == null || addon->RootNode == null)
        {
            hiddenAddons.Remove(addonName);
            return;
        }

        // Only the root node is hidden: the addon stays open, so its values keep updating and its buttons still work for Artisan
        if (P.Config.HideSynthesisWindow)
        {
            if (addon->RootNode->IsVisible())
                addon->RootNode->ToggleVisibility(false);
            hiddenAddons.Add(addonName);
        }
        else if (hiddenAddons.Remove(addonName))
        {
            addon->RootNode->ToggleVisibility(true);
        }
    }

    public static void Dispose()
    {
        foreach (var addonName in hiddenAddons)
        {
            var addon = (AtkUnitBase*)Svc.GameGui.GetAddonByName(addonName).Address;
            if (addon != null && addon->RootNode != null)
                addon->RootNode->ToggleVisibility(true);
        }
        hiddenAddons.Clear();
    }
}
