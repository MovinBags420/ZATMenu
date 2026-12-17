using System;
using System.Collections.Generic;
using SteamTemplate.Gameplay.Player;
using SteamTemplate.Gameplay;
using SteamTemplate.Gameplay.Interaction;
using SteamTemplate.Gameplay.Zombies;
using Unity.Collections;
using Unity.Netcode;
using UnityEngine;

namespace ZATCarryBody
{
    // Networking for corpse carrying. The host is the authority and moves the body.
    // Clients with this mod ask the host to pick up / drop / throw, and the host streams the body position
    // to every client with the mod so they can all watch it being carried.
    internal static class CarryNet
    {
        const string ReqMsg = "ZATCarry.Req.v1";
        const string VisMsg = "ZATCarry.Vis.v1";

        static Action<ulong, FastBufferReader> reqAct, visAct;
        static CustomMessagingManager hostMsg, clientMsg;
        static IntPtr hostPtr, clientPtr;
        static readonly Dictionary<ulong, float> modClients = new Dictionary<ulong, float>();
        static readonly List<ulong> tmpIds = new List<ulong>();

        public static bool ClientCarrying;
        public static bool ClientThrowing;
        static ulong myCorpse;
        static float nextHello, nextPose, nextVis, oDownAt, pendingUntil;
        static bool oDown;

        sealed class View
        {
            public CorpseSearch Search;
            public ZombieRagdoll Ragdoll;
            public Rigidbody[] Bodies;
            public bool[] Grav, Kin;
            public Collider[] Cols;
            public bool[] ColOn;
            public Vector3 Target;
            public float Last;
        }
        static readonly Dictionary<ulong, View> views = new Dictionary<ulong, View>();

        // ---------------- byte helpers ----------------
        static void PutF(List<byte> b, float f) { b.AddRange(BitConverter.GetBytes(f)); }
        static void PutV(List<byte> b, Vector3 v) { PutF(b, v.x); PutF(b, v.y); PutF(b, v.z); }
        static void PutU(List<byte> b, ulong u) { b.AddRange(BitConverter.GetBytes(u)); }

        static byte[] Read(FastBufferReader r, int n)
        {
            var a = new byte[n];
            for (int i = 0; i < n; i++) { byte v; r.ReadByteSafe(out v); a[i] = v; }
            return a;
        }
        static Vector3 GetV(byte[] a, int o) { return new Vector3(BitConverter.ToSingle(a, o), BitConverter.ToSingle(a, o + 4), BitConverter.ToSingle(a, o + 8)); }

        static void Send(CustomMessagingManager m, string name, ulong to, List<byte> data)
        {
            var w = new FastBufferWriter(data.Count + 8, Allocator.Temp, data.Count + 8);
            try
            {
                for (int i = 0; i < data.Count; i++) w.WriteByteSafe(data[i]);
                m.SendNamedMessage(name, to, w, NetworkDelivery.ReliableSequenced);
            }
            finally { w.Dispose(); }
        }

        // ---------------- tick ----------------
        public static void Tick()
        {
            var nm = NetworkManager.Singleton;
            if (nm == null || !nm.IsListening) { ResetClient(); return; }
            try
            {
                if (nm.IsServer) { HostTick(nm); }
                else if (nm.IsConnectedClient) { ClientTick(nm); }
            }
            catch (Exception e) { Plugin.Logger.LogWarning("[CarryNet] " + e.Message); }
        }

        // ---------------- host ----------------
        static void HostTick(NetworkManager nm)
        {
            var m = nm.CustomMessagingManager;
            if (m == null) return;
            if (m.Pointer != hostPtr)
            {
                hostMsg = m; hostPtr = m.Pointer;
                reqAct = new Action<ulong, FastBufferReader>(OnReq);
                m.RegisterNamedMessageHandler(ReqMsg,
                    Il2CppInterop.Runtime.DelegateSupport.ConvertDelegate<CustomMessagingManager.HandleNamedMessageDelegate>(reqAct));
                modClients.Clear();
                Plugin.Logger.LogInfo("[CarryNet] host listening for carry requests");
            }

            CorpseCarryRuntime.TickRemote();

            if (Time.unscaledTime >= nextVis)
            {
                nextVis = Time.unscaledTime + 0.05f;
                tmpIds.Clear();
                foreach (var kv in modClients) if (Time.unscaledTime - kv.Value > 15f) tmpIds.Add(kv.Key);
                foreach (var id in tmpIds) modClients.Remove(id);
                if (modClients.Count > 0)
                {
                    CorpseCarryRuntime.ForEachVis((corpse, carrier, pos, _) =>
                    {
                        var d = new List<byte>(29);
                        d.Add(1); PutU(d, corpse); PutU(d, carrier); PutV(d, pos);
                        foreach (var id in modClients.Keys) Send(m, VisMsg, id, d);
                    });
                }
            }
        }

        public static void BroadcastEnd(ulong corpse, Vector3 pos)
        {
            var nm = NetworkManager.Singleton;
            if (nm == null || !nm.IsServer || hostMsg == null) return;
            var d = new List<byte>(29);
            d.Add(0); PutU(d, corpse); PutU(d, 0UL); PutV(d, pos);
            foreach (var id in modClients.Keys) { try { Send(hostMsg, VisMsg, id, d); } catch { } }
        }

        static void OnReq(ulong sender, FastBufferReader r)
        {
            try
            {
                var a = Read(r, 45);
                byte op = a[0];
                ulong corpse = BitConverter.ToUInt64(a, 1);
                Vector3 pp = GetV(a, 9), cp = GetV(a, 21), cf = GetV(a, 33);
                modClients[sender] = Time.unscaledTime;
                switch (op)
                {
                    case 1: CorpseCarryRuntime.TryPickupRemote(sender, corpse, pp, cp, cf); break;
                    case 2: CorpseCarryRuntime.RemoteDrop(sender); break;
                    case 3: CorpseCarryRuntime.RemoteThrow(sender); break;
                    case 4: CorpseCarryRuntime.RemotePose(sender, pp, cp, cf); break;
                }
            }
            catch (Exception e) { Plugin.Logger.LogWarning("[CarryNet] req: " + e.Message); }
        }

        // ---------------- client ----------------
        static void ResetClient()
        {
            if (views.Count > 0) foreach (var v in new List<View>(views.Values)) Restore(v);
            views.Clear();
            ClientCarrying = false; ClientThrowing = false; hostPtr = IntPtr.Zero; clientPtr = IntPtr.Zero;
            hostMsg = null; clientMsg = null; oDown = false;
        }

        static void SendReq(byte op, ulong corpse, Transform player, Transform cam)
        {
            var d = new List<byte>(45);
            d.Add(op); PutU(d, corpse);
            PutV(d, player != null ? player.position : Vector3.zero);
            PutV(d, cam != null ? cam.position : Vector3.zero);
            PutV(d, cam != null ? cam.forward : Vector3.forward);
            Send(clientMsg, ReqMsg, NetworkManager.ServerClientId, d);
        }

        static void ClientTick(NetworkManager nm)
        {
            var m = nm.CustomMessagingManager;
            if (m == null) return;
            if (m.Pointer != clientPtr)
            {
                clientMsg = m; clientPtr = m.Pointer; nextHello = 0f;
                visAct = new Action<ulong, FastBufferReader>(OnVis);
                m.RegisterNamedMessageHandler(VisMsg,
                    Il2CppInterop.Runtime.DelegateSupport.ConvertDelegate<CustomMessagingManager.HandleNamedMessageDelegate>(visAct));
                Plugin.Logger.LogInfo("[CarryNet] connected to host");
            }

            var owner = PlayerController.Owner;
            var interactor = owner != null ? owner.Interactor : null;
            Transform pl = interactor != null ? interactor.Player : null;
            Transform cam = interactor != null ? interactor.CameraTransform : null;

            if (Time.unscaledTime >= nextHello)
            {
                nextHello = Time.unscaledTime + 5f;
                SendReq(0, 0UL, pl, cam);
            }
            if (interactor == null || pl == null || cam == null) return;

            if (!ClientCarrying)
            {
                if (Input.GetKeyDown(KeyCode.O) && Time.unscaledTime > pendingUntil)
                {
                    var corpse = CorpseCarryRuntime.FindAimedCorpse(interactor);
                    if (corpse != null)
                    {
                        SendReq(1, corpse.CorpseNetId, pl, cam);
                        pendingUntil = Time.unscaledTime + 1f;
                    }
                }
                return;
            }

            if (Time.unscaledTime >= nextPose)
            {
                nextPose = Time.unscaledTime + 0.05f;
                SendReq(4, myCorpse, pl, cam);
            }
            if (ClientThrowing) return;
            if (!oDown && Input.GetKeyDown(KeyCode.O)) { oDown = true; oDownAt = Time.unscaledTime; }
            if (oDown && Input.GetKey(KeyCode.O) && Time.unscaledTime - oDownAt >= 0.6f)
            {
                oDown = false; ClientThrowing = true;
                SendReq(3, myCorpse, pl, cam);
            }
            else if (oDown && Input.GetKeyUp(KeyCode.O))
            {
                oDown = false;
                SendReq(2, myCorpse, pl, cam);
            }
        }

        static void OnVis(ulong sender, FastBufferReader r)
        {
            try
            {
                var a = Read(r, 29);
                byte op = a[0];
                ulong corpse = BitConverter.ToUInt64(a, 1);
                ulong carrier = BitConverter.ToUInt64(a, 9);
                Vector3 pos = GetV(a, 17);
                var nm = NetworkManager.Singleton;
                if (op == 0)
                {
                    View ev;
                    if (views.TryGetValue(corpse, out ev))
                    {
                        if (ev.Ragdoll != null) ev.Ragdoll.transform.position = pos;
                        Restore(ev);
                        views.Remove(corpse);
                    }
                    if (corpse == myCorpse) { ClientCarrying = false; ClientThrowing = false; myCorpse = 0UL; }
                    return;
                }
                View v;
                if (!views.TryGetValue(corpse, out v))
                {
                    v = Create(corpse);
                    if (v == null) return;
                    views[corpse] = v;
                }
                v.Target = pos; v.Last = Time.unscaledTime;
                if (nm != null && carrier == nm.LocalClientId) { ClientCarrying = true; myCorpse = corpse; }
            }
            catch (Exception e) { Plugin.Logger.LogWarning("[CarryNet] vis: " + e.Message); }
        }

        static View Create(ulong corpse)
        {
            var search = CorpseSearch.Find(corpse);
            if (search == null) return null;
            var rd = search.GetComponent<ZombieRagdoll>();
            if (rd == null) rd = search.GetComponentInParent<ZombieRagdoll>();
            if (rd == null) rd = search.GetComponentInChildren<ZombieRagdoll>(true);
            if (rd == null) return null;
            var v = new View { Search = search, Ragdoll = rd, Target = rd.transform.position, Last = Time.unscaledTime };
            var bs = rd.GetComponentsInChildren<Rigidbody>(true);
            v.Bodies = new Rigidbody[bs.Length]; v.Grav = new bool[bs.Length]; v.Kin = new bool[bs.Length];
            for (int i = 0; i < bs.Length; i++)
            {
                var b = bs[i]; v.Bodies[i] = b;
                if (b == null) continue;
                v.Grav[i] = b.useGravity; v.Kin[i] = b.isKinematic;
                b.velocity = Vector3.zero; b.angularVelocity = Vector3.zero;
                b.useGravity = false; b.isKinematic = true;
            }
            var cs = rd.GetComponentsInChildren<Collider>(true);
            v.Cols = new Collider[cs.Length]; v.ColOn = new bool[cs.Length];
            for (int i = 0; i < cs.Length; i++)
            {
                var c = cs[i]; v.Cols[i] = c;
                if (c == null) continue;
                v.ColOn[i] = c.enabled;
                if (!c.isTrigger) c.enabled = false;
            }
            return v;
        }

        static void Restore(View v)
        {
            if (v == null) return;
            for (int i = 0; i < v.Cols.Length; i++) if (v.Cols[i] != null) v.Cols[i].enabled = v.ColOn[i];
            for (int i = 0; i < v.Bodies.Length; i++)
            {
                var b = v.Bodies[i];
                if (b == null) continue;
                b.useGravity = v.Grav[i]; b.isKinematic = v.Kin[i];
            }
        }

        public static void LateTick()
        {
            if (views.Count == 0) return;
            List<ulong> dead = null;
            foreach (var kv in views)
            {
                var v = kv.Value;
                if (v.Ragdoll == null || Time.unscaledTime - v.Last > 3f)
                {
                    if (dead == null) dead = new List<ulong>();
                    dead.Add(kv.Key);
                    continue;
                }
                var t = v.Ragdoll.transform;
                t.position = Vector3.Lerp(t.position, v.Target, 0.6f);
            }
            if (dead != null)
                foreach (var id in dead)
                {
                    View v; if (views.TryGetValue(id, out v)) Restore(v);
                    views.Remove(id);
                    if (id == myCorpse) { ClientCarrying = false; ClientThrowing = false; }
                }
        }
    }
}
