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
            var patchTypes = new Type[0]; // world looting restrictions were removed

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

        static bool quitting;
        void OnApplicationQuit() { quitting = true; }

        void OnDestroy()
        {
            if (quitting) return; // touching network objects while the game shuts down can crash it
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
}
