using System;
using BepInEx;
using BepInEx.Logging;
using BepInEx.Unity.IL2CPP;
using HarmonyLib;
using Il2CppInterop.Runtime.Injection;

namespace ZATTrees
{
    [BepInPlugin(Guid, "ZAT Trees", "1.0.0")]
    public class Plugin : BasePlugin
    {
        public const string Guid = "com.bagsmfr.zat.trees";
        internal static ManualLogSource Logger;

        public override void Load()
        {
            Logger = Log;
            TreeCfg.Init(Config);
            var harmony = new Harmony(Guid);
            var patchTypes = new Type[]
            {
                typeof(TreeRegrowPatch),
                typeof(LogYieldPatch),
            };
            foreach (var t in patchTypes)
            {
                try { harmony.PatchAll(t); Log.LogInfo("Patched " + t.Name); }
                catch (Exception e) { Log.LogError("Patch FAILED " + t.Name + ": " + e.Message); }
            }

            ClassInjector.RegisterTypeInIl2Cpp<TreesBehaviour>();
            AddComponent<TreesBehaviour>();
            Log.LogInfo("ZAT Trees loaded.");
        }
    }
}
