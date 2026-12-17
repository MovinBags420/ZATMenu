using System;
using HarmonyLib;
using UnityEngine;
using SteamTemplate.Gameplay.Player;

namespace ZATCarryBody
{
    internal static class Host
    {
        // True only when this machine is the server/host of a running session (solo counts as host).
        public static bool Is
        {
            get
            {
                try
                {
                    var nm = Unity.Netcode.NetworkManager.Singleton;
                    return nm != null && nm.IsListening && nm.IsServer;
                }
                catch { return false; }
            }
        }

        public static bool IsLocalPlayer(PlayerVitals v)
        {
            var o = PlayerVitals.Owner;
            return v != null && o != null && v.Pointer == o.Pointer;
        }
    }

    internal static class Hit
    {
        public static void Once(ref bool flag, string name)
        {
            if (flag) return;
            flag = true;
            Plugin.Logger.LogInfo("[ZATCarryBody] patch active: " + name);
        }
    }
}
