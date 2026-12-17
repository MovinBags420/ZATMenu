using System;
using System.Text;
using HarmonyLib;
using SteamTemplate.Gameplay.Building;
using SteamTemplate.Gameplay.Zombies;
using UnityEngine;

namespace ZATShelf
{
    // Diagnostics: logs when a zombie dies or takes damage right next to a shelf, so the cause can be found.
    internal static class ShelfDiag
    {
        static int logged;
        static bool dumped;

        public static void Report(string what, ZombieAgent z, object[] args)
        {
            try
            {
                if (logged >= 40 || z == null) return;
                var all = BuildPiece.All?.TryCast<Il2CppSystem.Collections.Generic.List<BuildPiece>>();
                if (all == null) return;
                BuildPiece best = null; float bestD = 3f;
                var p = z.transform.position;
                for (int i = 0; i < all.Count; i++)
                {
                    var bp = all[i];
                    if (bp == null || bp.PieceId != ShelfData.PieceId) continue;
                    float d = Vector3.Distance(bp.transform.position, p);
                    if (d < bestD) { bestD = d; best = bp; }
                }
                if (best == null) return;
                logged++;
                var sb = new StringBuilder();
                if (args != null) foreach (var a in args) sb.Append(a == null ? "null" : a.ToString()).Append(" | ");
                Plugin.Logger.LogInfo("[ShelfDiag] " + what + " zombie near shelf d=" + bestD.ToString("F2") + " args: " + sb);
                if (!dumped)
                {
                    dumped = true;
                    var comps = best.GetComponentsInChildren<Component>(true);
                    var cs = new StringBuilder();
                    foreach (var c in comps) if (c != null) cs.Append(c.GetIl2CppType().Name).Append(", ");
                    Plugin.Logger.LogInfo("[ShelfDiag] shelf components: " + cs);
                }
            }
            catch (Exception e) { Plugin.Logger.LogWarning("[ShelfDiag] " + e.Message); }
        }
    }

    [HarmonyPatch(typeof(ZombieAgent), "ApplyDamage")]
    internal static class ShelfDiagDamagePatch
    {
        static void Prefix(ZombieAgent __instance, object[] __args) { ShelfDiag.Report("ApplyDamage", __instance, __args); }
    }

    [HarmonyPatch(typeof(ZombieAgent), "Die")]
    internal static class ShelfDiagDiePatch
    {
        static void Prefix(ZombieAgent __instance, object[] __args) { ShelfDiag.Report("Die", __instance, __args); }
    }
}
