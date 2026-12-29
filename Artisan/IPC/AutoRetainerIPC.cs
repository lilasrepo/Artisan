using Artisan.Retainers;
using ECommons.DalamudServices;
using Dalamud.Game.ClientState.Conditions;
using Dalamud.Plugin.Services;
using ECommons;
using ECommons.Reflection;
using System;

namespace Artisan.IPC;

internal class AutoRetainerIPC : IDisposable
{
    /// <summary>True while Artisan is the one pausing AutoRetainer, so a pause from another plugin is never lifted.</summary>
    internal static bool PausedByUs { get; private set; }

    internal static bool IsRunning() => DalamudReflector.TryGetDalamudPlugin("AutoRetainer", out _, false, true);

    /// <summary>Whether it's working through tasks. Pausing it then would strand them, as it stops clicking through dialogue.</summary>
    internal static bool IsBusy()
    {
        if (!Integrations.AutoRetainer.Enabled || !IsRunning())
            return false;

        try
        {
            return Svc.PluginInterface.GetIpcSubscriber<bool>("AutoRetainer.PluginState.IsBusy").InvokeFunc();
        }
        catch (Exception ex)
        {
            ex.Log();
            return false;
        }
    }

    /// <summary>Pauses AutoRetainer until the retainer tasks finish or are aborted, and the bell is closed.</summary>
    /// <param name="hold">Keeps it paused until <see cref="Unsuppress"/> instead, for testing.</param>
    internal static void Suppress(bool hold = false)
    {
        if (PausedByUs || !Integrations.AutoRetainer.Enabled || !IsRunning())
            return;

        try
        {
            if (Svc.PluginInterface.GetIpcSubscriber<bool>("AutoRetainer.GetSuppressed").InvokeFunc())
                return;

            Svc.PluginInterface.GetIpcSubscriber<bool, object>("AutoRetainer.SetSuppressed").InvokeAction(true);
            PausedByUs = true;
            if (!hold)
                Svc.Framework.Update += UnsuppressWhenDone;
        }
        catch (Exception ex)
        {
            ex.Log();
        }
    }

    private static void UnsuppressWhenDone(IFramework framework)
    {
        // It would start on the retainer list if it was still open
        if (!RetainerInfo.TM.IsBusy && !Svc.Condition[ConditionFlag.OccupiedSummoningBell])
            Unsuppress();
    }

    internal static void Unsuppress()
    {
        if (!PausedByUs)
            return;

        PausedByUs = false;
        Svc.Framework.Update -= UnsuppressWhenDone;

        if (!IsRunning())
            return;

        try
        {
            Svc.PluginInterface.GetIpcSubscriber<bool, object>("AutoRetainer.SetSuppressed").InvokeAction(false);
        }
        catch (Exception ex)
        {
            ex.Log();
        }
    }

    public void Dispose() => Unsuppress();
}
