using ECommons;
using ECommons.DalamudServices;
using System;

namespace Artisan.RawInformation
{
    internal static class DalamudInfo
    {
        /// <summary>
        ///     Worked out once: the track can't change without restarting the game, and this is asked every frame
        ///     the main window is open.
        /// </summary>
        private static readonly Lazy<string?> testingBranch = new(ReadTestingBranch);

        /// <summary>
        ///     True when Dalamud is on a testing track (staging, or a pre-release API track) rather than release.
        ///     False when the track isn't known, so the warning only ever shows when it's certain.
        /// </summary>
        public static bool IsOnStaging() => testingBranch.Value is not null;

        /// <summary>The testing track Dalamud is on, as Dalamud names it (e.g. "stg"); null when on release or unknown.</summary>
        public static string? TestingBranch => testingBranch.Value;

        private static string? ReadTestingBranch()
        {
            try
            {
                // Null when the game wasn't started from XIVLauncher (other launchers, local Dalamud builds)
                // TODO(api13): Svc.PluginInterface.GetDalamudVersion()/IDalamudVersionInfo is API15-only;
                // TC treats the track as unknown -> "release", so the staging warning never shows.
                return null;
            }
            catch (Exception ex)
            {
                ex.Log("Couldn't read the Dalamud track; assuming release");
                return null;
            }
        }
    }
}
