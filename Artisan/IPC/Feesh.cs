using Artisan.GameData;
using Dalamud.Plugin.Ipc;
using ECommons.DalamudServices;
using ECommons.ImGuiMethods;
using ECommons.Reflection;
using System.Collections.Generic;
using System.Linq;

namespace Artisan.IPC
{
    internal static class Feesh
    {
        private const string Owner = "Artisan";

        private static ICallGateSubscriber<string, bool, object>? _catchListDone;

        internal static void Init()
        {
            _catchListDone = Svc.PluginInterface.GetIpcSubscriber<string, bool, object>("WahTools.Feesh.CatchListDone");
            _catchListDone.Subscribe(OnCatchListDone);
        }

        internal static void Dispose()
        {
            _catchListDone?.Unsubscribe(OnCatchListDone);
        }

        private static bool IsRunning() => DalamudReflector.TryGetDalamudPlugin("WahTools", out _, false, true);

        internal static bool IsEnabled() => Integrations.Feesh.Enabled && IsRunning();

        private static HashSet<uint>? _spearfishItemIds;
        
        internal static bool IsFish(uint itemId)
        {
            _spearfishItemIds ??= LuminaSheets.SpearfishingItemSheet?.Values.Select(x => x.Item.RowId).ToHashSet() ?? [];
            return LuminaSheets.FishingSpotItemIds?.Contains(itemId) == true || _spearfishItemIds.Contains(itemId);
        }

        internal static bool IsBusy()
        {
            if (!IsEnabled()) return false;
            return Svc.PluginInterface.GetIpcSubscriber<bool>("WahTools.IsBusy").InvokeFunc();
        }
        
        internal static bool CanFish(uint itemId)
        {
            if (!IsEnabled()) return false;

            try
            {
                return Svc.PluginInterface.GetIpcSubscriber<uint, bool>("WahTools.Feesh.CanCatch").InvokeFunc(itemId);
            }
            catch
            {
                return false;
            }
        }
        
        internal static bool Catch(uint itemId, int count) => CatchList([(itemId, count)]);

        internal static bool CatchList((uint ItemId, int Count)[] items)
        {
            if (!IsEnabled() || items.Length == 0) return false;
            return Svc.PluginInterface.GetIpcSubscriber<string, uint[], int[], bool, bool>("WahTools.Feesh.CatchList")
                .InvokeFunc(Owner, items.Select(x => x.ItemId).ToArray(), items.Select(x => x.Count).ToArray(), true);
        }

        internal static bool CancelCatch()
        {
            if (!IsRunning()) return false;
            return Svc.PluginInterface.GetIpcSubscriber<string, bool>("WahTools.Feesh.CancelCatch").InvokeFunc(Owner);
        }

        internal static void ReleaseAll()
        {
            if (!IsRunning()) return;

            try
            {
                Svc.PluginInterface.GetIpcSubscriber<string, bool>("WahTools.Feesh.ReleaseAll").InvokeFunc(Owner);
            }
            catch
            {
            }
        }

        internal static void Stop()
        {
            if (!IsRunning()) return;
            Svc.PluginInterface.GetIpcSubscriber<bool>("WahTools.Feesh.Stop").InvokeFunc();
        }

        private static void OnCatchListDone(string owner, bool done)
        {
            if (owner != Owner) return;

            if (done)
                Notify.Success(CraftingStrings.FeeshCaughtAllTheFish);
            else
                Notify.Error(CraftingStrings.FeeshStoppedBeforeCatchingAllTheFish);
        }
    }
}
