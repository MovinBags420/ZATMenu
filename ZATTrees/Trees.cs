using System;
using System.Collections.Generic;
using BepInEx.Configuration;
using HarmonyLib;
using SteamTemplate.WorldGen;
using Unity.Netcode;
using UnityEngine;

namespace ZATTrees
{
    internal static class TreeCfg
    {
        public static ConfigEntry<bool> NoTreeRegrow;
        public static ConfigEntry<float> StumpMinutes, LogYieldMult;

        public static void Init(ConfigFile f)
        {
            NoTreeRegrow = f.Bind("Trees", "TreesNeverRegrow", true, "Cut trees stay cut (host only).");
            StumpMinutes = f.Bind("Trees", "StumpRemoveMinutes", 3f, new ConfigDescription("Minutes after a tree is cut before its stump is removed (0 = never). Host only.", new AcceptableValueRange<float>(0f, 60f)));
            LogYieldMult = f.Bind("Trees", "LogYieldMultiplier", 2f, new ConfigDescription("Multiplier on logs dropped per tree.", new AcceptableValueRange<float>(1f, 10f)));
        }
    }

    [HarmonyPatch(typeof(WorldTrees), "get_RegrowDays")]
    internal static class TreeRegrowPatch
    {
        static bool seen;
        static void Postfix(ref int __result)
        {
            if (!TreeCfg.NoTreeRegrow.Value) return;
            __result = 1000000;
            Hit.Once(ref seen, "tree regrow disabled");
        }
    }

    [HarmonyPatch(typeof(WorldTrees), "LogYield")]
    internal static class LogYieldPatch
    {
        static bool seen;
        static void Postfix(ref int __result)
        {
            float m = TreeCfg.LogYieldMult.Value;
            if (m <= 1f || __result <= 0) return;
            __result = Mathf.Max(1, Mathf.RoundToInt(__result * m));
            Hit.Once(ref seen, "log yield x" + m);
        }
    }

    internal static class Trees
    {
        static float next;
        static readonly Dictionary<Vector2Int, float> stumpSeen = new Dictionary<Vector2Int, float>();
        static bool stumpLogged;

        public static void Tick()
        {
            if (Time.unscaledTime < next) return;
            next = Time.unscaledTime + 0.5f;
            var nm = NetworkManager.Singleton;
            if (nm == null || !nm.IsListening || !nm.IsServer) return;
            try { TickStumps(); } catch (Exception e) { Plugin.Logger.LogWarning("[Trees] stumps: " + e.Message); }
        }

        static void TickStumps()
        {
            float mins = TreeCfg.StumpMinutes.Value;
            var d = WorldTrees.s_stumps;
            if (d == null) return;
            int n = d.Count;
            if (mins <= 0f || n == 0) { stumpSeen.Clear(); return; }
            var arr = new Il2CppInterop.Runtime.InteropTypes.Arrays.Il2CppStructArray<Vector2Int>(n);
            d.Keys.CopyTo(arr, 0);
            var live = new HashSet<Vector2Int>();
            float now = Time.time;
            for (int i = 0; i < n; i++)
            {
                var k = arr[i]; live.Add(k);
                float seen;
                if (!stumpSeen.TryGetValue(k, out seen)) { stumpSeen[k] = now; continue; }
                if (now - seen < mins * 60f) continue;
                GameObject go = null;
                try { go = d[k]; } catch { }
                try { if (go != null) WorldTrees.RemoveStump(go); } catch (Exception e) { Plugin.Logger.LogWarning("[Trees] RemoveStump: " + e.Message); }
                try { d.Remove(k); } catch { }
                stumpSeen.Remove(k);
                if (!stumpLogged) { stumpLogged = true; Plugin.Logger.LogInfo("[Trees] removed an old stump"); }
            }
            var gone = new List<Vector2Int>();
            foreach (var k in stumpSeen.Keys) if (!live.Contains(k)) gone.Add(k);
            foreach (var k in gone) stumpSeen.Remove(k);
        }

    }

    public sealed class TreesBehaviour : MonoBehaviour
    {
        public TreesBehaviour(IntPtr ptr) : base(ptr) { }
        void Update() { Trees.Tick(); }
    }
}
