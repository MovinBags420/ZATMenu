using System;
using BepInEx;
using BepInEx.Configuration;
using BepInEx.Logging;
using BepInEx.Unity.IL2CPP;
using HarmonyLib;
using Il2CppInterop.Runtime.Injection;
using SteamTemplate.Gameplay;
using SteamTemplate.Gameplay.Building;
using SteamTemplate.Gameplay.Survival;
using UnityEngine;

namespace ZATQuickActions
{
    [BepInPlugin(Guid, "ZAT Quick Actions", "1.0.0")]
    public class Plugin : BasePlugin
    {
        public const string Guid = "com.bagsmfr.zat.quickactions";
        internal static ManualLogSource Logger;
        internal static ConfigEntry<float> BuildTimeScale, FillInterval;
        internal static ConfigEntry<KeyCode> FillKey;
        internal static ConfigEntry<bool> FillUsesAlt;

        public override void Load()
        {
            Logger = Log;
            BuildTimeScale = Config.Bind("Building", "BuildTimeScale", 0.25f, new ConfigDescription("Hold-to-build time multiplier. 1 = normal, 0.25 = four times faster.", new AcceptableValueRange<float>(0.05f, 1f)));
            FillKey = Config.Bind("Water", "FillKey", KeyCode.Y, "Hold this key while looking at a water source to keep filling bottles.");
            FillInterval = Config.Bind("Water", "FillIntervalSeconds", 0.6f, new ConfigDescription("Seconds between fills while the key is held.", new AcceptableValueRange<float>(0.1f, 3f)));
            FillUsesAlt = Config.Bind("Water", "UseAltInteract", true, "true = call the water source's alternate interact (fill). false = its normal interact.");

            var harmony = new Harmony(Guid);
            try { harmony.PatchAll(typeof(BuildTimePatch)); Log.LogInfo("Patched BuildTimePatch"); }
            catch (Exception e) { Log.LogError("Patch FAILED BuildTimePatch: " + e.Message); }

            ClassInjector.RegisterTypeInIl2Cpp<FillBehaviour>();
            AddComponent<FillBehaviour>();
            Log.LogInfo("ZAT Quick Actions loaded.");
        }
    }

    [HarmonyPatch(typeof(BuildMode), "BuildHoldSeconds")]
    internal static class BuildTimePatch
    {
        static void Postfix(ref float __result)
        {
            __result = Mathf.Max(0.05f, __result * Plugin.BuildTimeScale.Value);
        }
    }

    public class FillBehaviour : MonoBehaviour
    {
        public FillBehaviour(IntPtr ptr) : base(ptr) { }
        float next;
        int logged;

        void Update()
        {
            try
            {
                if (!Input.GetKey(Plugin.FillKey.Value)) return;
                if (Time.time < next) return;
                var owner = PlayerController.Owner;
                var interactor = owner != null ? owner.Interactor : null;
                if (interactor == null) return;
                var target = interactor.Target;
                if (target == null) return;
                var water = target.TryCast<WaterSources>();
                if (water == null) return;
                next = Time.time + Plugin.FillInterval.Value;
                if (Plugin.FillUsesAlt.Value) water.InteractAlt(interactor); else water.Interact(interactor);
                if (logged++ < 5) Plugin.Logger.LogInfo("[Fill] filled via " + (Plugin.FillUsesAlt.Value ? "InteractAlt" : "Interact"));
            }
            catch (Exception e)
            {
                if (logged++ < 5) Plugin.Logger.LogWarning("[Fill] " + e.Message);
            }
        }
    }
}
