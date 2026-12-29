using ECommons.DalamudServices;
using System;
using System.Collections.Generic;
using System.Linq;

namespace Artisan.IPC
{
    /// <summary>The plugins Artisan works with, and whether the player lets it.</summary>
    internal static class Integrations
    {
        internal enum PluginState { NotInstalled, NotRunning, Running }

        /// <param name="Id">What the player's choice is saved under. Never change it once released.</param>
        /// <param name="InternalNames">The plugin's internal name, or names if it has had several.</param>
        internal sealed record Integration(string Id, string Name, string[] InternalNames, Func<string> Description)
        {
            public bool Enabled
            {
                get => !P.Config.DisabledIntegrations.Contains(Id);
                set
                {
                    // Replaced rather than changed, as it's also read off the game thread
                    var disabled = new HashSet<string>(P.Config.DisabledIntegrations);
                    if (value) disabled.Remove(Id);
                    else disabled.Add(Id);
                    P.Config.DisabledIntegrations = disabled;
                }
            }

            public PluginState State
            {
                get
                {
                    RefreshStates();
                    return InternalNames.Select(x => states.GetValueOrDefault(x)).Max();
                }
            }
        }

        internal static readonly Integration
            MogVault = new("MogVault", "MogVault", ["MogVault"], () => SettingsStrings.IntegrationRetainerItems),
            AllaganTools = new("AllaganTools", "Allagan Tools", ["InventoryTools", "Allagan Tools"], () => SettingsStrings.IntegrationRetainerItems),
            AutoRetainer = new("AutoRetainer", "AutoRetainer", ["AutoRetainer"], () => SettingsStrings.IntegrationAutoRetainer),
            YesAlready = new("YesAlready", "Yes Already", ["YesAlready", "Yes Already"], () => SettingsStrings.IntegrationYesAlready),
            MappingTheRealm = new("MappingTheRealm", "MappingTheRealm", ["MappingTheRealm"], () => SettingsStrings.IntegrationMappingTheRealm),
            VNavmesh = new("vnavmesh", "vnavmesh", ["vnavmesh"], () => SettingsStrings.IntegrationVNavmesh),
            GatherChill = new("GatherChill", "Gather & Chill", ["GatherChill"], () => SettingsStrings.IntegrationGatherChill),
            GatherBuddy = new("GatherBuddy", "Gatherbuddy", ["GatherBuddy"], () => SettingsStrings.IntegrationGatherbuddy),
            Feesh = new("WahTools", "Feesh (WahTools)", ["WahTools"], () => SettingsStrings.IntegrationFeesh),
            MonsterLootHunter = new("MonsterLootHunter", "Monster Loot Hunter", ["MonsterLootHunter"], () => SettingsStrings.IntegrationMonsterLootHunter),
            Knightshopper = new("Knightshopper", "Knightshopper", ["Knightshopper"], () => SettingsStrings.IntegrationKnightshopper),
            ItemVendorLocation = new("ItemVendorLocation", "Item Vendor Location", ["ItemVendorLocation"], () => SettingsStrings.IntegrationItemVendorLocation),
            MarketBoard = new("MarketBoardPlugin", "Market Board", ["MarketBoardPlugin"], () => SettingsStrings.IntegrationMarketBoard),
            Lifestream = new("Lifestream", "Lifestream", ["Lifestream"], () => string.Format(SettingsStrings.IntegrationLifestream, SettingsStrings.FetchPricesFromUniversalis)),
            ChatTwo = new("ChatTwo", "Chat 2", ["ChatTwo"], () => SettingsStrings.IntegrationChatTwo),
            SimpleTweaks = new("SimpleTweaksPlugin", "Simple Tweaks", ["SimpleTweaksPlugin"], () => SettingsStrings.IntegrationSimpleTweaks);

        internal static readonly (Func<string> Heading, Integration[] Plugins)[] Groups =
        [
            (() => SettingsStrings.IntegrationsRetainers, [MogVault, AllaganTools, AutoRetainer, YesAlready, MappingTheRealm, VNavmesh]),
            (() => SettingsStrings.IntegrationsGathering, [GatherChill, GatherBuddy, Feesh, MonsterLootHunter]),
            (() => SettingsStrings.IntegrationsShopping, [Knightshopper, ItemVendorLocation, MarketBoard, Lifestream]),
            (() => SettingsStrings.Misc, [ChatTwo, SimpleTweaks]),
        ];

        private static Dictionary<string, PluginState> states = [];
        private static long statesCheckedAt = long.MinValue / 2;

        private static void RefreshStates()
        {
            var now = Environment.TickCount64;
            if (now - statesCheckedAt < 1000)
                return;
            statesCheckedAt = now;

            var found = new Dictionary<string, PluginState>();
            foreach (var plugin in Svc.PluginInterface.InstalledPlugins)
            {
                // A dev copy and an installed one share a name, so it's running if either is
                if (found.GetValueOrDefault(plugin.InternalName) != PluginState.Running)
                    found[plugin.InternalName] = plugin.IsLoaded ? PluginState.Running : PluginState.NotRunning;
            }
            states = found;
        }
    }
}
