using Dalamud.Game.ClientState.Objects.Types;
using ECommons.DalamudServices;
using MappingTheRealm.Ipc;
using System;
using System.Numerics;
using System.Threading;
using System.Threading.Tasks;

namespace Artisan.IPC
{
    // MappingTheRealm (https://github.com/Knightmore/MappingTheRealm) first, vnavmesh as the fallback
    internal static class Navigation
    {
        private const int MinimumMappingTheRealmApiVersion = 1;

        private static MappingTheRealmIpc? mappingTheRealm;
        private static CancellationTokenSource? mappingTheRealmRoute;
        private static Task? mappingTheRealmTask;
        private static bool vnavmeshFallbackPending;

        internal static void Init()
        {
            mappingTheRealm = new MappingTheRealmIpc(Svc.PluginInterface);
            VNavmesh.Init();
        }

        internal static bool MappingTheRealmUsable
        {
            get
            {
                if (!Integrations.MappingTheRealm.Enabled || mappingTheRealm is not { IsAvailable: true })
                    return false;

                try
                {
                    return mappingTheRealm.ApiVersion >= MinimumMappingTheRealmApiVersion;
                }
                catch (Exception)
                {
                    return false;
                }
            }
        }

        internal static int? MappingTheRealmApiVersion
        {
            get
            {
                try
                {
                    return mappingTheRealm is { IsAvailable: true } ? mappingTheRealm.ApiVersion : null;
                }
                catch (Exception)
                {
                    return null;
                }
            }
        }

        internal static bool MappingTheRealmPathingForArtisan
        {
            get
            {
                try
                {
                    return mappingTheRealm is { IsAvailable: true } && mappingTheRealm.IsPathingForCaller;
                }
                catch (Exception)
                {
                    return false;
                }
            }
        }

        internal static bool VNavmeshUsable => VNavmesh.IsEnabled() && VNavmesh.IsReady();

        internal static bool IsAvailable => MappingTheRealmUsable || VNavmeshUsable;

        internal static bool IsBusy => mappingTheRealmTask is { IsCompleted: false } || vnavmeshFallbackPending || MappingTheRealmPathingForArtisan || VNavmesh.IsBusy();

        internal static bool StartMovingTo(IGameObject target, float vnavmeshStopDistance)
        {
            Stop();

            if (MappingTheRealmUsable)
            {
                var territoryId = (uint)Svc.ClientState.TerritoryType;
                var position = target.Position;
                var baseId = target.BaseId;
                StartMappingTheRealmRoute(token => mappingTheRealm!.PathToInteractableAsync(territoryId, position, baseId, token), position, vnavmeshStopDistance);
                return true;
            }

            return VNavmeshUsable && VNavmesh.PathfindAndMoveCloseTo(target.Position, false, vnavmeshStopDistance);
        }

        internal static bool StartMovingToNearestEobj(uint[] eobjIds, IGameObject? vnavmeshTarget, float vnavmeshStopDistance) =>
            StartMovingToNearest(token => mappingTheRealm!.PathToNearestEobjAsync(eobjIds, token), vnavmeshTarget, vnavmeshStopDistance);

        internal static bool StartMovingToNearestMender(IGameObject? vnavmeshTarget, float vnavmeshStopDistance) =>
            StartMovingToNearest(token => mappingTheRealm!.PathToNearestMenderAsync(token), vnavmeshTarget, vnavmeshStopDistance);

        private static bool StartMovingToNearest(Func<CancellationToken, Task> startMappingTheRealmRoute, IGameObject? vnavmeshTarget, float vnavmeshStopDistance)
        {
            Stop();

            if (MappingTheRealmUsable)
            {
                StartMappingTheRealmRoute(startMappingTheRealmRoute, vnavmeshTarget?.Position, vnavmeshStopDistance);
                return true;
            }

            return vnavmeshTarget is not null && VNavmeshUsable && VNavmesh.PathfindAndMoveCloseTo(vnavmeshTarget.Position, false, vnavmeshStopDistance);
        }

        private static void StartMappingTheRealmRoute(Func<CancellationToken, Task> startRoute, Vector3? vnavmeshFallbackPosition, float vnavmeshStopDistance)
        {
            var route = new CancellationTokenSource();
            mappingTheRealmRoute = route;

            mappingTheRealmTask = startRoute(route.Token)
                .ContinueWith(finished =>
                {
                    if (!finished.IsFaulted || route.IsCancellationRequested)
                        return;

                    Svc.Log.Warning(finished.Exception!.GetBaseException(), "MappingTheRealm couldn't reach the target.");
                    if (vnavmeshFallbackPosition is not { } position)
                        return;

                    vnavmeshFallbackPending = true;
                    Svc.Framework.RunOnFrameworkThread(() =>
                    {
                        vnavmeshFallbackPending = false;
                        if (route == mappingTheRealmRoute && !route.IsCancellationRequested && VNavmeshUsable)
                            VNavmesh.PathfindAndMoveCloseTo(position, false, vnavmeshStopDistance);
                    });
                }, TaskScheduler.Default);
        }

        internal static void Stop()
        {
            if (mappingTheRealmRoute is { } route)
            {
                mappingTheRealmRoute = null;
                try
                {
                    route.Cancel();
                }
                catch (AggregateException ex)
                {
                    Svc.Log.Error(ex, "Stopping the MappingTheRealm route failed.");
                }
                route.Dispose();
            }

            if (MappingTheRealmPathingForArtisan)
            {
                mappingTheRealm!.Stop();
                Svc.Log.Information($"Asked MappingTheRealm to stop; still pathing for Artisan: {MappingTheRealmPathingForArtisan}");
            }
            mappingTheRealmTask = null;
            vnavmeshFallbackPending = false;

            if (VNavmesh.IsEnabled())
                VNavmesh.Stop();
        }
    }
}
