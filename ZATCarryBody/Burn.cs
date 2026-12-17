using System;
using System.Collections.Generic;
using BepInEx.Configuration;
using SteamTemplate.Gameplay.Building;
using SteamTemplate.Gameplay.Inventory;
using SteamTemplate.Gameplay.Zombies;
using Unity.Netcode;
using UnityEngine;

namespace ZATCarryBody
{
    internal static class BodyCfg
    {
        public static ConfigEntry<bool> BurnBodies;
        public static ConfigEntry<float> BurnSeconds, BonesPerBody;

        public static void Init(ConfigFile f)
        {
            BurnBodies = f.Bind("Bodies", "BurnBodies", true, "Dead zombies next to a burning campfire/fire disappear after a few seconds (host only).");
            BurnSeconds = f.Bind("Bodies", "BurnSeconds", 5f, new ConfigDescription("Seconds a body must burn before it disappears.", new AcceptableValueRange<float>(1f, 60f)));
            BonesPerBody = f.Bind("Bodies", "BonesPerBurnedBody", 3f, new ConfigDescription("Bones dropped where a burned body was (0 = none).", new AcceptableValueRange<float>(0f, 20f)));
        }
    }

    internal static class Burn
    {
        static float next;
        static readonly Dictionary<int, float> burn = new Dictionary<int, float>();
        static bool burnLogged;

        public static void Tick()
        {
            if (Time.unscaledTime < next) return;
            next = Time.unscaledTime + 0.5f;
            var nm = NetworkManager.Singleton;
            if (nm == null || !nm.IsListening || !nm.IsServer) return;
            try { TickBurn(); } catch (Exception e) { Plugin.Logger.LogWarning("[CarryBody] burn: " + e.Message); }
        }

        static ItemDefinition boneDef; static bool boneSearched;
        static ItemDefinition FindBone()
        {
            if (boneSearched) return boneDef;
            var db = ItemDatabase.Active;
            if (db == null || db.Items == null) return null;
            boneSearched = true;
            var names = new List<string>();
            for (int i = 0; i < db.Items.Length; i++)
            {
                var d = db.Items[i];
                if (d == null || string.IsNullOrEmpty(d.DisplayName)) continue;
                if (d.DisplayName.IndexOf("bone", StringComparison.OrdinalIgnoreCase) < 0) continue;
                names.Add(d.DisplayName + "#" + d.ItemId);
                if (boneDef == null || d.DisplayName.Length < boneDef.DisplayName.Length) boneDef = d;
            }
            Plugin.Logger.LogInfo("[CarryBody] bone items: " + (names.Count == 0 ? "NONE FOUND" : string.Join(", ", names)) + (boneDef != null ? "  -> using " + boneDef.DisplayName : ""));
            return boneDef;
        }

        static void DropBones(Vector3 at)
        {
            try
            {
                int n = Mathf.RoundToInt(BodyCfg.BonesPerBody.Value);
                if (n <= 0) return;
                var def = FindBone();
                if (def == null) return;
                for (int i = 0; i < n; i++)
                {
                    var pl = new PickupPayload();
                    pl.Kind = 0;
                    pl.Id = (ushort)def.ItemId;
                    pl.Count = 1;
                    float a = i * 2.094f;
                    var pos = at + new Vector3(Mathf.Cos(a) * 0.35f, 0.4f, Mathf.Sin(a) * 0.35f);
                    PickupNetwork.RequestSpawn(ref pl, pos, UnityEngine.Random.Range(0f, 360f));
                }
                Plugin.Logger.LogInfo("[CarryBody] dropped " + n + " x " + def.DisplayName + " at " + at);
            }
            catch (Exception ex) { Plugin.Logger.LogWarning("[CarryBody] bones: " + ex.Message); }
        }

        static void TickBurn()
        {
            if (!BodyCfg.BurnBodies.Value) { burn.Clear(); return; }
            var fires = UnityEngine.Object.FindObjectsOfType<FireStationFunction>();
            var pts = new List<Vector3>();
            for (int i = 0; i < fires.Length; i++) { var f = fires[i]; if (f != null && f.Burning) pts.Add(f.transform.position); }
            if (pts.Count == 0) { burn.Clear(); return; }
            var rds = UnityEngine.Object.FindObjectsOfType<ZombieRagdoll>();
            var near = new HashSet<int>();
            for (int i = 0; i < rds.Length; i++)
            {
                var r = rds[i];
                if (r == null || !r.IsCorpse) continue;
                Vector3 p = r.transform.position;
                bool close = false;
                for (int j = 0; j < pts.Count; j++) if ((pts[j] - p).sqrMagnitude < 2.6f * 2.6f) { close = true; break; }
                if (!close) continue;
                int id = r.GetInstanceID();
                near.Add(id);
                float t; burn.TryGetValue(id, out t);
                t += 0.5f; burn[id] = t;
                if (t < BodyCfg.BurnSeconds.Value) continue;
                DropBones(p);
                var no = r.GetComponentInParent<NetworkObject>();
                if (no != null && no.IsSpawned) no.Despawn(true);
                else UnityEngine.Object.Destroy(r.gameObject);
                burn.Remove(id);
                if (!burnLogged) { burnLogged = true; Plugin.Logger.LogInfo("[CarryBody] burned a body away"); }
            }
            var drop = new List<int>();
            foreach (var k in burn.Keys) if (!near.Contains(k)) drop.Add(k);
            foreach (var k in drop) burn.Remove(k);
        }
    }

    public sealed class CarryBehaviour : MonoBehaviour
    {
        public CarryBehaviour(IntPtr ptr) : base(ptr) { }
        void Update() { CorpseCarryRuntime.TickKeyboard(); Burn.Tick(); CarryNet.Tick(); }
        void LateUpdate() { CorpseCarryRuntime.LateTick(); CarryNet.LateTick(); }
        void OnGUI()
        {
            var nm = Unity.Netcode.NetworkManager.Singleton;
            if (nm != null && nm.IsListening) CorpseCarryRuntime.DrawHint();
        }
    }
}
