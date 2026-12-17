using System;
using BepInEx;
using BepInEx.Unity.IL2CPP;
using HarmonyLib;
using Il2CppInterop.Runtime.Injection;
using SteamTemplate.Gameplay.Inventory;
using SteamTemplate.Gameplay.Interaction;
using SteamTemplate.Gameplay.Player;
using SteamTemplate.UI.HUD;
using SteamTemplate.UI.Inventory;
using Unity.Netcode;
using SteamTemplate.WorldGen;
using UnityEngine;

namespace ZATMenuClient
{
    [BepInPlugin(Guid, "ZAT Menu Client", "1.0.0")]
    public class ClientPlugin : BasePlugin
    {
        public const string Guid = "com.bagsmfr.zatmenu.client";
        internal static BepInEx.Logging.ManualLogSource Logger;

        public override void Load()
        {
            Logger = Log;
            var harmony = new Harmony(Guid);

            // Every patch class must be listed here or it will never be applied.
            var patchTypes = new[]
            {
                typeof(WorldPickupCanTakePatch),
                typeof(WorldPickupInteractPatch),
                typeof(LootContainerInteractPatch),
                typeof(HudQuickLootPatch),
                typeof(HudQuickLootTakeAllPatch),
                typeof(InventoryPanelLootPatch),
                typeof(InventoryPanelTakeGroupPatch),
                typeof(InventoryPanelTakeAllPatch),
                typeof(PlayerInventoryPickupPatch),
            };

            foreach (var type in patchTypes)
            {
                try { harmony.PatchAll(type); Log.LogInfo("Patched " + type.Name); }
                catch (Exception e) { Log.LogError("Patch FAILED " + type.Name + ": " + e.Message); }
            }

            ClassInjector.RegisterTypeInIl2Cpp<ClientPermissionSync>();
            AddComponent<ClientPermissionSync>();
            Log.LogInfo("ZAT Menu Client loaded.");
        }
    }

    internal static class ClientAccess
    {
        static float waitingSince = -1f;
        public static bool IsAllowed
        {
            get
            {
                var manager = NetworkManager.Singleton;
                if (manager == null || !manager.IsListening || manager.IsServer)
                {
                    waitingSince = -1f;
                    return true;
                }
                if (ClientPermissionSync.ReceivedPermission)
                    return ClientPermissionSync.Approved;
                // No answer from the host: it probably does not run the mod menu, so do not block anything.
                if (waitingSince < 0f) waitingSince = Time.unscaledTime;
                return Time.unscaledTime - waitingSince > 8f;
            }
        }

        public static bool ShouldBlock(PlayerInteractor interactor)
        {
            if (IsAllowed) return false;
            var manager = NetworkManager.Singleton;
            if (manager == null || !manager.IsListening || manager.IsServer) return false;
            if (interactor == null) return true;
            var networkObject = interactor.GetComponentInParent<NetworkObject>();
            return networkObject == null ||
                   networkObject.OwnerClientId == manager.LocalClientId;
        }
    }

    public sealed class ClientPermissionSync : MonoBehaviour
    {
        const string ClientHelloMessage = "ZATMenu.ClientHello.v1";
        const string ClientAccessMessage = "ZATMenu.ClientAccess.v1";
        static Action<ulong, FastBufferReader> accessAction, teleportAction;
        const string TeleportMessage = "ZATMenu.Teleport.v1";
        static bool helloLogged;
        static bool approved;
        static bool receivedPermission;

        CustomMessagingManager messaging;
        IntPtr messagingPointer;
        float nextHello;

        public ClientPermissionSync(IntPtr ptr) : base(ptr) { }

        public static bool Approved => approved;
        public static bool ReceivedPermission => receivedPermission;

        void Update()
        {
            var manager = NetworkManager.Singleton;
            if (manager == null || !manager.IsListening || manager.IsServer ||
                !manager.IsConnectedClient)
            {
                approved = false;
                receivedPermission = false;
                helloLogged = false;
                if (messaging != null)
                {
                    messaging.UnregisterNamedMessageHandler(ClientAccessMessage);
                    messaging.UnregisterNamedMessageHandler(TeleportMessage);
                messaging.UnregisterNamedMessageHandler(TeleportMessage);
                    messaging = null;
                    messagingPointer = IntPtr.Zero;
                }
                return;
            }

            var currentMessaging = manager.CustomMessagingManager;
            if (currentMessaging == null) return;

            // Re-bind when the messaging manager instance changes (session restart, etc.).
            if (currentMessaging.Pointer != messagingPointer)
            {
                if (messaging != null)
                    messaging.UnregisterNamedMessageHandler(ClientAccessMessage);
                    messaging.UnregisterNamedMessageHandler(TeleportMessage);
                messaging.UnregisterNamedMessageHandler(TeleportMessage);

                messaging = currentMessaging;
                messagingPointer = currentMessaging.Pointer;
                approved = false;
                receivedPermission = false;
                nextHello = 0f;
                accessAction = new Action<ulong, FastBufferReader>(OnAccessMessage);
                teleportAction = new Action<ulong, FastBufferReader>(OnTeleportMessage);
                messaging.RegisterNamedMessageHandler(ClientAccessMessage,
                    Il2CppInterop.Runtime.DelegateSupport.ConvertDelegate<
                        CustomMessagingManager.HandleNamedMessageDelegate>(accessAction));
                messaging.RegisterNamedMessageHandler(TeleportMessage,
                    Il2CppInterop.Runtime.DelegateSupport.ConvertDelegate<
                        CustomMessagingManager.HandleNamedMessageDelegate>(teleportAction));
                ClientPlugin.Logger.LogInfo("[Client] connected to host, saying hello");
            }

            if (receivedPermission || Time.unscaledTime < nextHello) return;

            var writer = new FastBufferWriter(1, Unity.Collections.Allocator.Temp, 1);
            try
            {
                writer.WriteByteSafe(1);
                messaging.SendNamedMessage(ClientHelloMessage, NetworkManager.ServerClientId,
                    writer, NetworkDelivery.ReliableSequenced);
            }
            finally
            {
                writer.Dispose();
            }
            nextHello = Time.unscaledTime + 2f;
            if (!helloLogged) { helloLogged = true; ClientPlugin.Logger.LogInfo("[Client] hello sent to host"); }
        }

        static void OnTeleportMessage(ulong senderClientId, FastBufferReader reader)
        {
            var manager = NetworkManager.Singleton;
            if (manager == null || senderClientId != NetworkManager.ServerClientId) return;
            var b = new byte[16];
            for (int i = 0; i < 16; i++) { byte v; reader.ReadByteSafe(out v); b[i] = v; }
            var pos = new Vector3(BitConverter.ToSingle(b, 0), BitConverter.ToSingle(b, 4), BitConverter.ToSingle(b, 8));
            float yaw = BitConverter.ToSingle(b, 12);
            VoxelWorldRuntime.TeleportLocal(pos, yaw);
            ClientPlugin.Logger.LogInfo("[Client] host teleported me");
        }

        void OnDestroy()
        {
            if (messaging != null)
            {
                messaging.UnregisterNamedMessageHandler(ClientAccessMessage);
                messaging.UnregisterNamedMessageHandler(TeleportMessage);
                messaging = null;
                messagingPointer = IntPtr.Zero;
            }
        }

        static void OnAccessMessage(ulong senderClientId, FastBufferReader reader)
        {
            var manager = NetworkManager.Singleton;
            if (manager == null || senderClientId != NetworkManager.ServerClientId) return;
            byte value;
            reader.ReadByteSafe(out value);
            approved = value == 1;
            receivedPermission = true;
            ClientPlugin.Logger.LogInfo("[PlayerAccess] host permission received: " + approved);
        }
    }

    // ── World pickups ────────────────────────────────────────────────────────

    [HarmonyPatch(typeof(WorldPickup), "CanTake")]
    internal static class WorldPickupCanTakePatch
    {
        static bool Prefix(PlayerInteractor __0, ref string __1, ref bool __result)
        {
            if (!ClientAccess.ShouldBlock(__0)) return true;
            __1 = "Waiting for host approval";
            __result = false;
            return false;
        }
    }

    [HarmonyPatch(typeof(WorldPickup), "Interact")]
    internal static class WorldPickupInteractPatch
    {
        static bool Prefix(PlayerInteractor __0)
        {
            return !ClientAccess.ShouldBlock(__0);
        }
    }

    // ── Loot containers ──────────────────────────────────────────────────────

    [HarmonyPatch(typeof(LootContainer), "Interact")]
    internal static class LootContainerInteractPatch
    {
        static bool Prefix(PlayerInteractor __0)
        {
            return !ClientAccess.ShouldBlock(__0);
        }
    }

    // ── HUD quick loot ───────────────────────────────────────────────────────

    [HarmonyPatch]
    internal static class HudQuickLootPatch
    {
        static System.Reflection.MethodBase TargetMethod()
        {
            return AccessTools.Method(typeof(HudQuickLoot), nameof(HudQuickLoot.TakeSelected));
        }

        static bool Prefix()
        {
            return ClientAccess.IsAllowed;
        }
    }

    [HarmonyPatch]
    internal static class HudQuickLootTakeAllPatch
    {
        static System.Reflection.MethodBase TargetMethod()
        {
            return AccessTools.Method(typeof(HudQuickLoot), nameof(HudQuickLoot.TakeAll));
        }

        static bool Prefix()
        {
            return ClientAccess.IsAllowed;
        }
    }

    // ── Inventory panel ──────────────────────────────────────────────────────

    [HarmonyPatch]
    internal static class InventoryPanelLootPatch
    {
        static System.Reflection.MethodBase TargetMethod()
        {
            return AccessTools.Method(typeof(InventoryPanel), nameof(InventoryPanel.TakeFromSource));
        }

        static bool Prefix(ref bool __result)
        {
            if (ClientAccess.IsAllowed) return true;
            __result = false;
            return false;
        }
    }

    [HarmonyPatch]
    internal static class InventoryPanelTakeGroupPatch
    {
        static System.Reflection.MethodBase TargetMethod()
        {
            return AccessTools.Method(typeof(InventoryPanel), nameof(InventoryPanel.TakeGroup));
        }

        static bool Prefix(ref bool __result)
        {
            if (ClientAccess.IsAllowed) return true;
            __result = false;
            return false;
        }
    }

    [HarmonyPatch]
    internal static class InventoryPanelTakeAllPatch
    {
        static System.Reflection.MethodBase TargetMethod()
        {
            return AccessTools.Method(typeof(InventoryPanel), nameof(InventoryPanel.TakeAll));
        }

        static bool Prefix()
        {
            return ClientAccess.IsAllowed;
        }
    }

    // ── Direct inventory pickup ──────────────────────────────────────────────

    [HarmonyPatch(typeof(PlayerInventory), "TryPickup")]
    internal static class PlayerInventoryPickupPatch
    {
        static bool Prefix(PlayerInventory __instance, ref int __result)
        {
            if (ClientAccess.IsAllowed) return true;
            var manager = NetworkManager.Singleton;
            var networkObject = __instance != null
                ? __instance.GetComponentInParent<NetworkObject>()
                : null;
            if (manager == null || networkObject == null ||
                networkObject.OwnerClientId != manager.LocalClientId)
                return true;
            __result = 0;
            return false;
        }
    }
}
