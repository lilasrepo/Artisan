using Dalamud.Game.ClientState.Objects.Enums;
using Dalamud.Game.ClientState.Objects.Types;
using ECommons.DalamudServices;
using Lumina.Excel.Sheets;
using System.Linq;
using System.Numerics;

namespace Artisan.GameData
{
    internal static class Menders
    {
        // ENpcData entry for the repair menu, the same check RepairManager uses
        private const uint RepairEventId = 720915;

        private static int? count;

        internal static int Count => count ??= LuminaSheets.Sheet<ENpcBase>().Count(OffersRepairs);

        private static bool OffersRepairs(ENpcBase npc) => npc.ENpcData.Any(x => x.RowId == RepairEventId);

        private static bool IsMender(IGameObject obj) =>
            obj.ObjectKind == ObjectKind.EventNpc && LuminaSheets.Sheet<ENpcBase>().TryGetRow(obj.DataId, out var npc) && OffersRepairs(npc);

        internal static IGameObject? NearestInSight()
        {
            if (Svc.ClientState.LocalPlayer is not { } player)
                return null;

            return Svc.Objects
                .Where(x => x.IsTargetable && IsMender(x))
                .MinBy(x => Vector3.Distance(x.Position, player.Position));
        }
    }
}
