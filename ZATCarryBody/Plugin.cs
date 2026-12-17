using System;
using BepInEx;
using BepInEx.Logging;
using BepInEx.Unity.IL2CPP;
using HarmonyLib;
using Il2CppInterop.Runtime.Injection;

namespace ZATCarryBody
{
    [BepInPlugin(Guid, "ZAT Carry Body", "1.0.0")]
    public class Plugin : BasePlugin
    {
        public const string Guid = "com.bagsmfr.zat.carrybody";
        internal static ManualLogSource Logger;

        public override void Load()
        {
            Logger = Log;
            BodyCfg.Init(Config);
            var harmony = new Harmony(Guid);
            var patchTypes = new Type[]
            {
                typeof(CorpseCarrySnapshotPatch),
            };
            foreach (var t in patchTypes)
            {
                try { harmony.PatchAll(t); Log.LogInfo("Patched " + t.Name); }
                catch (Exception e) { Log.LogError("Patch FAILED " + t.Name + ": " + e.Message); }
            }

            ClassInjector.RegisterTypeInIl2Cpp<CarryBehaviour>();
            AddComponent<CarryBehaviour>();
            Log.LogInfo("ZAT Carry Body loaded.");
        }
    }
}
