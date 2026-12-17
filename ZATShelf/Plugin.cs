using System;
using BepInEx;
using BepInEx.Logging;
using BepInEx.Unity.IL2CPP;
using HarmonyLib;
using Il2CppInterop.Runtime.Injection;

namespace ZATShelf
{
    [BepInPlugin(Guid, "ZAT Organization Shelf", "1.0.0")]
    public class Plugin : BasePlugin
    {
        public const string Guid = "com.bagsmfr.zat.shelf";
        internal static ManualLogSource Logger;

        public override void Load()
        {
            Logger = Log;

            var harmony = new Harmony(Guid);
            var patchTypes = new Type[]
            {
                typeof(ShelfCatalogPatch),
                typeof(ShelfVisualPatch),
                typeof(ShelfGhostPatch),
                typeof(ShelfPoseFreePatch),
                typeof(ShelfPoseMovePatch),
                typeof(ShelfServerValidatePatch),
                typeof(ShelfWouldBeSupportedPatch),
                typeof(ShelfGhostStabilityPatch),
                typeof(ShelfStorageInteractionTargetPatch),
                typeof(ShelfDiagDamagePatch),
                typeof(ShelfDiagDiePatch),
            };
            foreach (var t in patchTypes)
            {
                try { harmony.PatchAll(t); Log.LogInfo("Patched " + t.Name); }
                catch (Exception e) { Log.LogError("Patch FAILED " + t.Name + ": " + e.Message); }
            }

            Log.LogInfo("ZAT Organization Shelf loaded.");
        }
    }
}
