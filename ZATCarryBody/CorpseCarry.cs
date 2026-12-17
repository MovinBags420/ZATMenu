using System;
using System.Collections.Generic;
using HarmonyLib;
using SteamTemplate.Gameplay;
using SteamTemplate.Gameplay.Interaction;
using SteamTemplate.Gameplay.Inventory;
using SteamTemplate.Gameplay.Player;
using SteamTemplate.Gameplay.Zombies;
using UnityEngine;

namespace ZATCarryBody
{
    internal static class CorpseCarryRuntime
    {
        private sealed class CarryState
        {
            public CorpseSearch Search;
            public ZombieAgent Agent;
            public ZombieRagdoll Ragdoll;
            public PlayerInteractor Interactor;
            public Transform Player;
            public Transform Camera;
            public Rigidbody[] Bodies;
            public bool[] BodyUseGravity;
            public bool[] BodyIsKinematic;
            public CollisionDetectionMode[] BodyCollisionModes;
            public Collider[] Colliders;
            public bool[] ColliderEnabled;
            public bool SearchEnabled;
            public float BottomOffset;
            public float SweepRadius;
            public bool HasLandingGround;
            public float LandingGroundY;
            public bool AltDown;
            public float AltDownAt;
            public bool Throwing;
            public float ThrowStartedAt;
            public Vector3 ThrowVelocity;
            public ulong CarrierId;
            public ulong CorpseId;
            public bool Remote;
            public GameObject ProxyPlayer;
            public GameObject ProxyCam;
            public float LastPose;
        }

        private sealed class RecentSync
        {
            public ZombieAgent Agent;
            public float Until;
        }

        private const float ThrowHoldSeconds = 0.6f;
        private const float ThrowSpeed = 6.5f;
        private const float ThrowLift = 1.6f;
        private const float ThrowGravity = -9.81f;
        private const float PickupAimDistance = 2.8f;
        private const float MaxThrowSeconds = 2.5f;
        private const float CarryDistance = 0.35f;
        private const float CarryRootHeight = 0.8f;
        private const float CarryBottomHeight = 0.35f;
        private const float DropDistance = 1.5f;
        private const float GroundProbeHeight = 8f;
        private const float GroundProbeDistance = 30f;

        private static CarryState _carried;
        private static readonly Dictionary<ulong, CarryState> _remote = new Dictionary<ulong, CarryState>();

        internal static List<object> AllCarries()
        {
            var l = new List<object>();
            if (_carried != null) l.Add(_carried);
            foreach (var kv in _remote) l.Add(kv.Value);
            return l;
        }
        private static readonly List<RecentSync> RecentSyncs = new List<RecentSync>();
        private static int _aimCacheFrame = -1;
        private static IntPtr _aimCacheInteractor;
        private static CorpseSearch _aimCacheCorpse;
        private static GUIStyle _promptKeyStyle;
        private static GUIStyle _promptVerbStyle;
        private static GUIStyle _promptActionStyle;

        public static bool IsCarrying => _carried != null;
        internal static void DrawPromptPublic(Camera cam, Transform t, string key, string verb, string action, float off) { DrawPrompt(cam, t, key, verb, action, off); }

        public static bool IsCarryTarget(CorpseSearch search)
        {
            if (search == null) return false;

            var ragdoll = search.GetComponent<ZombieRagdoll>();
            if (ragdoll == null) ragdoll = search.GetComponentInParent<ZombieRagdoll>();
            if (ragdoll == null) ragdoll = search.GetComponentInChildren<ZombieRagdoll>(true);

            return ragdoll != null && ragdoll.IsCorpse;
        }

        public static CorpseSearch FindAimedCorpse(PlayerInteractor interactor)
        {
            if (interactor == null) return null;
            if (_aimCacheFrame == Time.frameCount && _aimCacheInteractor == interactor.Pointer)
                return _aimCacheCorpse;

            _aimCacheFrame = Time.frameCount;
            _aimCacheInteractor = interactor.Pointer;
            _aimCacheCorpse = null;

            if (interactor.CameraTransform == null || interactor.Player == null)
                return null;

            var camera = interactor.CameraTransform;
            var player = interactor.Player;
            var aimRay = new Ray(camera.position, camera.forward);
            var controller = interactor.GetComponentInParent<PlayerController>();
            if (controller != null && controller.CameraRig != null && !controller.CameraRig.FirstPerson)
            {
                var renderCamera = Camera.main;
                if (renderCamera != null)
                    aimRay = renderCamera.ViewportPointToRay(new Vector3(0.5f, 0.5f, 0f));
            }

            float rayDistance = Vector3.Distance(aimRay.origin, player.position) + PickupAimDistance;
            var hits = Physics.RaycastAll(aimRay, rayDistance, ~0, QueryTriggerInteraction.Collide);
            float nearest = float.MaxValue;
            for (int i = 0; i < hits.Length; i++)
            {
                var hit = hits[i];
                if (hit.distance >= nearest || hit.collider == null ||
                    hit.transform == player || hit.transform.IsChildOf(player))
                    continue;

                var corpse = hit.collider.GetComponentInParent<CorpseSearch>();
                if (corpse == null || !IsCarryTarget(corpse) ||
                    Vector3.Distance(player.position, corpse.transform.position) > PickupAimDistance + 0.5f)
                    continue;

                nearest = hit.distance;
                _aimCacheCorpse = corpse;
            }

            return _aimCacheCorpse;
        }

        public static bool IsCarrier(PlayerInteractor interactor)
        {
            return _carried != null && interactor != null &&
                _carried.Interactor != null &&
                interactor.Pointer == _carried.Interactor.Pointer;
        }

        public static bool TryPickup(CorpseSearch search, PlayerInteractor interactor)
        {
            if (!Host.Is)
            {
                Plugin.Logger.LogWarning("[CorpseCarry] Pickup requires host authority.");
                return false;
            }
            if (_carried != null || search == null || interactor == null) return false;
            if (!IsOwnerInteractor(interactor)) return false;
            if (IsAlreadyCarried(search)) return false;
            var st = BeginCarry(search, interactor, interactor.Player, interactor.CameraTransform);
            if (st == null) return false;
            var nm = Unity.Netcode.NetworkManager.Singleton;
            st.CarrierId = nm != null ? nm.LocalClientId : 0UL;
            st.CorpseId = search.CorpseNetId;
            _carried = st;
            MoveHeldBody(st);
            return true;
        }

        internal static bool IsAlreadyCarried(CorpseSearch search)
        {
            foreach (var o in AllCarries())
            {
                var c = (CarryState)o;
                if (c.Search != null && search != null && c.Search.Pointer == search.Pointer) return true;
            }
            return false;
        }

        internal static bool TryPickupRemote(ulong clientId, ulong corpseId, Vector3 playerPos, Vector3 camPos, Vector3 camFwd)
        {
            if (!Host.Is || _remote.ContainsKey(clientId)) return false;
            var search = CorpseSearch.Find(corpseId);
            if (search == null || !IsCarryTarget(search) || IsAlreadyCarried(search)) return false;
            if (Vector3.Distance(playerPos, search.transform.position) > 7f) return false;
            var pp = new GameObject("ZATCarryProxyPlayer");
            var pc = new GameObject("ZATCarryProxyCam");
            UnityEngine.Object.DontDestroyOnLoad(pp); UnityEngine.Object.DontDestroyOnLoad(pc);
            ApplyProxy(pp.transform, pc.transform, playerPos, camPos, camFwd);
            var st = BeginCarry(search, null, pp.transform, pc.transform);
            if (st == null) { UnityEngine.Object.Destroy(pp); UnityEngine.Object.Destroy(pc); return false; }
            st.Remote = true; st.CarrierId = clientId; st.CorpseId = corpseId;
            st.ProxyPlayer = pp; st.ProxyCam = pc; st.LastPose = Time.time;
            _remote[clientId] = st;
            MoveHeldBody(st);
            return true;
        }

        private static void ApplyProxy(Transform player, Transform cam, Vector3 playerPos, Vector3 camPos, Vector3 camFwd)
        {
            player.position = playerPos;
            if (camFwd.sqrMagnitude > 0.0001f)
            {
                cam.rotation = Quaternion.LookRotation(camFwd.normalized, Vector3.up);
                var flat = Vector3.ProjectOnPlane(camFwd, Vector3.up);
                if (flat.sqrMagnitude > 0.0001f) player.rotation = Quaternion.LookRotation(flat.normalized, Vector3.up);
            }
            cam.position = camPos;
        }

        internal static void RemotePose(ulong clientId, Vector3 playerPos, Vector3 camPos, Vector3 camFwd)
        {
            CarryState st;
            if (!_remote.TryGetValue(clientId, out st) || st.ProxyPlayer == null) return;
            ApplyProxy(st.ProxyPlayer.transform, st.ProxyCam.transform, playerPos, camPos, camFwd);
            st.LastPose = Time.time;
        }

        internal static void RemoteDrop(ulong clientId)
        {
            CarryState st;
            if (_remote.TryGetValue(clientId, out st) && !st.Throwing) DropAtGround(st);
        }

        internal static void RemoteThrow(ulong clientId)
        {
            CarryState st;
            if (_remote.TryGetValue(clientId, out st) && !st.Throwing) BeginThrow(st);
        }

        internal static void TickRemote()
        {
            foreach (var o in AllCarries())
            {
                var st = (CarryState)o;
                if (!st.Remote) continue;
                if (st.Ragdoll == null || st.Camera == null || st.Player == null || Time.time - st.LastPose > 3f) { Finish(st, 1f); continue; }
                if (st.Throwing) AdvanceThrow(st);
            }
        }

        internal static void ForEachVis(Action<ulong, ulong, Vector3, bool> cb)
        {
            foreach (var o in AllCarries())
            {
                var st = (CarryState)o;
                if (st.Ragdoll == null) continue;
                cb(st.CorpseId, st.CarrierId, st.Ragdoll.transform.position, true);
            }
        }

        private static CarryState BeginCarry(CorpseSearch search, PlayerInteractor interactor, Transform playerT, Transform cameraT)
        {
            if (search == null) return null;
            if (!IsCarryTarget(search)) return null;

            var ragdoll = search.GetComponent<ZombieRagdoll>();
            if (ragdoll == null) ragdoll = search.GetComponentInParent<ZombieRagdoll>();
            if (ragdoll == null) ragdoll = search.GetComponentInChildren<ZombieRagdoll>(true);

            var bodies = ragdoll.GetComponentsInChildren<Rigidbody>(true);
            if (bodies == null || bodies.Length == 0)
            {
                Plugin.Logger.LogWarning("[CorpseCarry] Pickup failed: corpse has no ragdoll rigidbodies.");
                return null;
            }

            var colliders = ragdoll.GetComponentsInChildren<Collider>(true);
            if (colliders == null || colliders.Length == 0)
            {
                Plugin.Logger.LogWarning("[CorpseCarry] Pickup failed: corpse has no colliders.");
                return null;
            }

            var bodyArray = ToArray<Rigidbody>(bodies);
            var bodyUseGravity = new bool[bodyArray.Length];
            var bodyIsKinematic = new bool[bodyArray.Length];
            var bodyCollisionModes = new CollisionDetectionMode[bodyArray.Length];
            for (int i = 0; i < bodyArray.Length; i++)
            {
                var body = bodyArray[i];
                if (body == null) continue;
                bodyUseGravity[i] = body.useGravity;
                bodyIsKinematic[i] = body.isKinematic;
                bodyCollisionModes[i] = body.collisionDetectionMode;
            }

            var root = ragdoll.transform;
            float minY = root.position.y;
            float sweepRadius = 0.25f;
            bool foundBodyCollider = false;
            var colliderEnabled = new bool[colliders.Length];
            for (int i = 0; i < colliders.Length; i++)
            {
                var col = colliders[i];
                colliderEnabled[i] = col != null && col.enabled;
                if (col == null || !col.enabled || col.isTrigger) continue;

                if (!foundBodyCollider || col.bounds.min.y < minY)
                    minY = col.bounds.min.y;
                sweepRadius = Mathf.Max(sweepRadius, Mathf.Max(col.bounds.extents.x, col.bounds.extents.z));
                foundBodyCollider = true;
            }

            var state = new CarryState
            {
                Search = search,
                Agent = search.GetComponent<ZombieAgent>(),
                Ragdoll = ragdoll,
                Interactor = interactor,
                Player = playerT,
                Camera = cameraT,
                Bodies = bodyArray,
                BodyUseGravity = bodyUseGravity,
                BodyIsKinematic = bodyIsKinematic,
                BodyCollisionModes = bodyCollisionModes,
                Colliders = ToArray<Collider>(colliders),
                ColliderEnabled = colliderEnabled,
                SearchEnabled = search.enabled,
                BottomOffset = foundBodyCollider ? minY - root.position.y : -0.5f,
                SweepRadius = Mathf.Clamp(sweepRadius, 0.25f, 0.7f)
            };
            if (state.Agent == null) state.Agent = ragdoll.GetComponentInParent<ZombieAgent>();

            if (state.Player == null || state.Camera == null || state.Bodies.Length == 0)
            {
                Plugin.Logger.LogWarning("[CorpseCarry] Pickup failed: player or camera reference is missing.");
                return null;
            }

            for (int i = 0; i < state.Bodies.Length; i++)
            {
                var body = state.Bodies[i];
                if (body == null) continue;
                body.velocity = Vector3.zero;
                body.angularVelocity = Vector3.zero;
                body.useGravity = false;
                body.isKinematic = true;
            }

            for (int i = 0; i < state.Colliders.Length; i++)
            {
                var col = state.Colliders[i];
                if (col != null && !col.isTrigger) col.enabled = false;
            }

            search.enabled = false;
            Plugin.Logger.LogInfo("[CorpseCarry] Picked up a corpse.");
            return state;
        }

        public static void TickKeyboard()
        {
            if (!Host.Is) return;
            var owner = PlayerController.Owner;
            var interactor = owner != null ? owner.Interactor : null;
            if (interactor == null) return;

            var state = _carried;
            if (state == null)
            {
                if (!Input.GetKeyDown(KeyCode.O)) return;
                var corpse = FindAimedCorpse(interactor);
                if (corpse == null)
                {
                    Plugin.Logger.LogInfo("[CorpseCarry] O pressed; no corpse found under the crosshair.");
                    return;
                }
                TryPickup(corpse, interactor);
                return;
            }

            if (!IsCarrier(interactor)) return;
            if (state.Ragdoll == null || state.Camera == null || state.Player == null)
            {
                Finish(state, 1f);
                return;
            }

            if (state.Throwing)
            {
                AdvanceThrow(state);
                return;
            }

            if (!state.AltDown && Input.GetKeyDown(KeyCode.O))
            {
                state.AltDown = true;
                state.AltDownAt = Time.time;
            }

            if (state.AltDown && Input.GetKey(KeyCode.O) && Time.time - state.AltDownAt >= ThrowHoldSeconds)
            {
                BeginThrow(state);
                return;
            }

            if (state.AltDown && Input.GetKeyUp(KeyCode.O))
            {
                DropAtGround(state);
            }
        }

        public static void LateTick()
        {
            if (!Host.Is) return;
            foreach (var o in AllCarries())
            {
                var state = (CarryState)o;
                if (state.Throwing) continue;
                if (state.Ragdoll == null || state.Camera == null || state.Player == null)
                {
                    Finish(state, 1f);
                    continue;
                }
                MoveHeldBody(state);
            }
        }

        public static bool ShouldForceSnapshot(ZombieAgent agent)
        {
            if (agent == null) return false;
            foreach (var o in AllCarries())
            {
                var c = (CarryState)o;
                if (c.Agent != null && c.Agent.Pointer == agent.Pointer) return true;
            }

            for (int i = RecentSyncs.Count - 1; i >= 0; i--)
            {
                var recent = RecentSyncs[i];
                if (recent.Agent == null || Time.time > recent.Until)
                {
                    RecentSyncs.RemoveAt(i);
                    continue;
                }
                if (recent.Agent.Pointer == agent.Pointer) return true;
            }

            return false;
        }

        public static void DrawHint()
        {
            var camera = Camera.main;
            if (camera == null) return;

            if (CarryNet.ClientCarrying)
            {
                var me = PlayerController.Owner;
                if (me != null && me.Interactor != null && me.Interactor.Player != null)
                    DrawPrompt(camera, me.Interactor.Player, "O", CarryNet.ClientThrowing ? "" : "TAP",
                        CarryNet.ClientThrowing ? "THROWING BODY" : "DROP / HOLD THROW", 0f);
            }
            else if (_carried != null)
            {
                if (_carried.Ragdoll == null) return;
                DrawPrompt(camera, _carried.Player, "O",
                    _carried.Throwing ? "" : "TAP",
                    _carried.Throwing ? "THROWING BODY" : "DROP / HOLD THROW", 0f);
            }
            else
            {
                var owner = PlayerController.Owner;
                var interactor = owner != null ? owner.Interactor : null;
                var corpse = interactor != null ? FindAimedCorpse(interactor) : null;
                if (corpse == null) return;
                DrawPrompt(camera, corpse.transform, "O", "PRESS",
                    "PICK UP BODY",
                    Screen.height * 0.15f);
            }
        }

        private static void DrawPrompt(Camera camera, Transform target, string key,
            string verb, string action, float verticalOffset)
        {
            if (camera == null || target == null) return;

            var screen = camera.WorldToScreenPoint(target.position + Vector3.up * 0.9f);
            if (screen.z <= 0f) return;

            if (_promptKeyStyle == null)
            {
                _promptKeyStyle = new GUIStyle(GUI.skin.label);
                _promptKeyStyle.alignment = TextAnchor.MiddleCenter;
                _promptKeyStyle.fontSize = 12;
                _promptKeyStyle.fontStyle = FontStyle.Bold;
                _promptKeyStyle.normal.textColor = new Color(0.08f, 0.08f, 0.08f);

                _promptVerbStyle = new GUIStyle(GUI.skin.label);
                _promptVerbStyle.alignment = TextAnchor.MiddleLeft;
                _promptVerbStyle.fontSize = 10;
                _promptVerbStyle.fontStyle = FontStyle.Bold;
                _promptVerbStyle.normal.textColor = new Color(1f, 0.78f, 0.32f);

                _promptActionStyle = new GUIStyle(GUI.skin.label);
                _promptActionStyle.alignment = TextAnchor.MiddleLeft;
                _promptActionStyle.fontSize = 12;
                _promptActionStyle.fontStyle = FontStyle.Bold;
                _promptActionStyle.normal.textColor = Color.white;
            }

            float width = action.Length >= 17 ? 250f : 200f;
            const float height = 28f;
            float x = Mathf.Clamp(screen.x - width * 0.5f, 4f,
                Mathf.Max(4f, Screen.width - width - 4f));
            float y = Mathf.Clamp(Screen.height - screen.y - height - 12f + verticalOffset, 4f,
                Mathf.Max(4f, Screen.height - height - 4f));
            var panel = new Rect(x, y, width, height);
            Color previous = GUI.color;

            GUI.color = new Color(0.02f, 0.02f, 0.025f, 0.92f);
            GUI.DrawTexture(panel, Texture2D.whiteTexture);

            var keyBorder = new Rect(x + 5f, y + 3f, 26f, 22f);
            GUI.color = new Color(0.05f, 0.05f, 0.05f, 1f);
            GUI.DrawTexture(keyBorder, Texture2D.whiteTexture);
            GUI.color = new Color(0.88f, 0.88f, 0.84f, 1f);
            GUI.DrawTexture(new Rect(keyBorder.x + 1f, keyBorder.y + 1f,
                keyBorder.width - 2f, keyBorder.height - 2f), Texture2D.whiteTexture);

            GUI.color = Color.white;
            GUI.Label(keyBorder, key, _promptKeyStyle);
            if (!string.IsNullOrEmpty(verb))
                GUI.Label(new Rect(x + 37f, y, 37f, height), verb, _promptVerbStyle);
            GUI.Label(new Rect(x + (string.IsNullOrEmpty(verb) ? 37f : 74f),
                y, width - (string.IsNullOrEmpty(verb) ? 42f : 79f), height),
                action, _promptActionStyle);
            GUI.color = previous;
        }

        private static bool IsOwnerInteractor(PlayerInteractor interactor)
        {
            var owner = PlayerController.Owner;
            if (owner == null || owner.Interactor == null) return false;
            return owner.Interactor.Pointer == interactor.Pointer;
        }

        private static T[] ToArray<T>(Il2CppInterop.Runtime.InteropTypes.Arrays.Il2CppArrayBase<T> source)
            where T : UnityEngine.Object
        {
            var result = new T[source.Length];
            for (int i = 0; i < source.Length; i++) result[i] = source[i];
            return result;
        }

        private static void MoveHeldBody(CarryState state)
        {
            Vector3 forward = Vector3.ProjectOnPlane(state.Camera.forward, Vector3.up);
            if (forward.sqrMagnitude < 0.001f)
                forward = Vector3.ProjectOnPlane(state.Player.forward, Vector3.up);
            forward.Normalize();

            Vector3 position = state.Player.position + forward * CarryDistance +
                Vector3.up * CarryRootHeight;
            MoveRagdoll(state, position);
        }

        private static void DropAtGround(CarryState state)
        {
            Vector3 forward = Vector3.ProjectOnPlane(state.Camera.forward, Vector3.up);
            if (forward.sqrMagnitude < 0.001f)
                forward = Vector3.ProjectOnPlane(state.Player.forward, Vector3.up);
            forward.Normalize();

            Vector3 target = state.Player.position + forward * DropDistance;
            Vector3 position = target + Vector3.up * (CarryBottomHeight - state.BottomOffset);
            var hits = Physics.RaycastAll(
                target + Vector3.up * GroundProbeHeight,
                Vector3.down,
                GroundProbeDistance,
                ~0,
                QueryTriggerInteraction.Ignore);
            float nearest = float.MaxValue;
            RaycastHit closest = default;
            bool found = false;
            for (int i = 0; i < hits.Length; i++)
            {
                var hit = hits[i];
                if (hit.distance >= nearest || hit.normal.y <= 0.35f ||
                    IsIgnoredHit(state, hit.transform) ||
                    hit.collider.GetComponentInParent<WorldPickup>() != null)
                    continue;

                nearest = hit.distance;
                closest = hit;
                found = true;
            }

            if (found)
            {
                state.HasLandingGround = true;
                state.LandingGroundY = closest.point.y;
                position.y = closest.point.y + 0.1f - state.BottomOffset;
            }

            MoveRagdoll(state, position);
            Plugin.Logger.LogInfo("[CorpseCarry] Drop placement groundFound=" + found +
                ", bottomOffset=" + state.BottomOffset + ", rootY=" + position.y);
            Finish(state, 1.5f);
        }

        private static void BeginThrow(CarryState state)
        {
            state.AltDown = false;
            state.Throwing = true;
            state.ThrowStartedAt = Time.time;
            state.ThrowVelocity = (state.Camera.forward * ThrowSpeed) + (Vector3.up * ThrowLift);
        }

        private static void AdvanceThrow(CarryState state)
        {
            if (Time.time - state.ThrowStartedAt >= MaxThrowSeconds)
            {
                Finish(state, 2f);
                return;
            }

            float dt = Mathf.Min(Time.deltaTime, 0.05f);
            if (dt <= 0f) return;

            Vector3 current = state.Ragdoll.transform.position;
            Vector3 displacement = state.ThrowVelocity * dt;
            Vector3 next = current + displacement;
            state.ThrowVelocity += Vector3.up * (ThrowGravity * dt);

            if (displacement.sqrMagnitude > 0.0001f)
            {
                Vector3 direction = displacement.normalized;
                Vector3 origin = current + Vector3.up * state.SweepRadius;
                Vector3 right = Vector3.Cross(direction, Vector3.up);
                if (right.sqrMagnitude < 0.001f)
                    right = Vector3.ProjectOnPlane(state.Camera.right, direction);
                if (right.sqrMagnitude < 0.001f) right = Vector3.right;
                right.Normalize();
                Vector3 perpendicular = Vector3.Cross(right, direction).normalized;
                float nearest = float.MaxValue;
                RaycastHit closest = default;
                bool found = false;
                for (int sample = 0; sample < 5; sample++)
                {
                    Vector3 offset = Vector3.zero;
                    if (sample == 1) offset = right * state.SweepRadius;
                    else if (sample == 2) offset = -right * state.SweepRadius;
                    else if (sample == 3) offset = perpendicular * state.SweepRadius;
                    else if (sample == 4) offset = -perpendicular * state.SweepRadius;

                    var hits = Physics.RaycastAll(origin + offset, direction,
                        displacement.magnitude + 0.05f, ~0,
                        QueryTriggerInteraction.Ignore);
                    for (int i = 0; i < hits.Length; i++)
                    {
                        var hit = hits[i];
                        if (hit.distance >= nearest || IsIgnoredHit(state, hit.transform)) continue;

                        nearest = hit.distance;
                        closest = hit;
                        found = true;
                    }
                }

                if (found)
                {
                    float travel = Mathf.Max(0f, closest.distance - 0.03f);
                    next = current + direction * travel;
                    if (closest.normal.y > 0.35f)
                    {
                        state.HasLandingGround = true;
                        state.LandingGroundY = closest.point.y;
                        next.y = closest.point.y + 0.1f - state.BottomOffset;
                        state.ThrowVelocity.y = 0f;
                    }
                    FinishAt(state, next, 2f);
                    return;
                }
            }

            if (state.ThrowVelocity.y < 0f)
            {
                var groundHits = Physics.RaycastAll(
                    next + Vector3.up * GroundProbeHeight,
                    Vector3.down,
                    GroundProbeDistance,
                    ~0,
                    QueryTriggerInteraction.Ignore);
                float nearestGround = float.MaxValue;
                RaycastHit ground = default;
                bool foundGround = false;
                for (int i = 0; i < groundHits.Length; i++)
                {
                    var hit = groundHits[i];
                    if (hit.distance >= nearestGround || hit.normal.y <= 0.35f ||
                        IsIgnoredHit(state, hit.transform) ||
                        hit.collider.GetComponentInParent<WorldPickup>() != null)
                        continue;

                    nearestGround = hit.distance;
                    ground = hit;
                    foundGround = true;
                }

                if (foundGround && next.y + state.BottomOffset <= ground.point.y + 0.02f)
                {
                    state.HasLandingGround = true;
                    state.LandingGroundY = ground.point.y;
                    next.y = ground.point.y + 0.1f - state.BottomOffset;
                    state.ThrowVelocity.y = 0f;
                    FinishAt(state, next, 2f);
                    return;
                }
            }

            MoveRagdoll(state, next);
        }

        private static bool IsIgnoredHit(CarryState state, Transform hit)
        {
            return hit == null || hit == state.Ragdoll.transform ||
                hit.IsChildOf(state.Ragdoll.transform) || hit == state.Player ||
                hit.IsChildOf(state.Player);
        }

        private static void FinishAt(CarryState state, Vector3 position, float syncSeconds)
        {
            MoveRagdoll(state, position);
            Finish(state, syncSeconds);
        }

        private static void MoveRagdoll(CarryState state, Vector3 position)
        {
            if (state.Ragdoll == null) return;
            state.Ragdoll.transform.position = position;
            Physics.SyncTransforms();
        }

        private static void Finish(CarryState state, float syncSeconds)
        {
            if (state.Search != null) state.Search.enabled = state.SearchEnabled;

            int enabledColliderCount = 0;
            for (int i = 0; i < state.Colliders.Length; i++)
            {
                var col = state.Colliders[i];
                if (col == null) continue;
                col.enabled = state.ColliderEnabled[i];
                if (col.enabled && !col.isTrigger) enabledColliderCount++;
            }
            if (enabledColliderCount == 0)
            {
                for (int i = 0; i < state.Colliders.Length; i++)
                {
                    var col = state.Colliders[i];
                    if (col == null || col.isTrigger) continue;
                    col.enabled = true;
                    enabledColliderCount++;
                }
            }
            Physics.SyncTransforms();

            if (state.HasLandingGround && state.Ragdoll != null)
            {
                float lowestY = float.MaxValue;
                for (int i = 0; i < state.Colliders.Length; i++)
                {
                    var col = state.Colliders[i];
                    if (col == null || !col.enabled || col.isTrigger) continue;
                    lowestY = Mathf.Min(lowestY, col.bounds.min.y);
                }
                if (lowestY < float.MaxValue && lowestY < state.LandingGroundY + 0.1f)
                {
                    var position = state.Ragdoll.transform.position;
                    position.y += state.LandingGroundY + 0.1f - lowestY;
                    MoveRagdoll(state, position);
                }
            }

            for (int i = 0; i < state.Bodies.Length; i++)
            {
                var body = state.Bodies[i];
                if (body == null) continue;
                body.collisionDetectionMode = state.BodyCollisionModes[i];
                body.useGravity = state.BodyUseGravity[i];
                body.isKinematic = state.BodyIsKinematic[i];
                if (!body.isKinematic)
                {
                    body.velocity = Vector3.zero;
                    body.angularVelocity = Vector3.zero;
                    body.WakeUp();
                }
            }
            Physics.SyncTransforms();
            if (state.Ragdoll != null)
                Plugin.Logger.LogInfo("[CorpseCarry] Released corpse via " +
                    (state.Throwing ? "throw" : "drop") + ": rootY=" +
                    state.Ragdoll.transform.position.y + ", bottomOffset=" +
                    state.BottomOffset + ", solidColliders=" + enabledColliderCount);

            if (state.Agent != null)
            {
                RecentSyncs.Add(new RecentSync
                {
                    Agent = state.Agent,
                    Until = Time.time + syncSeconds
                });
            }

            if (_carried == state) _carried = null;
            else if (state.Remote)
            {
                _remote.Remove(state.CarrierId);
                if (state.ProxyPlayer != null) UnityEngine.Object.Destroy(state.ProxyPlayer);
                if (state.ProxyCam != null) UnityEngine.Object.Destroy(state.ProxyCam);
            }
            if (state.Ragdoll != null) CarryNet.BroadcastEnd(state.CorpseId, state.Ragdoll.transform.position);
        }
    }

    [HarmonyPatch(typeof(ZombieSnapshot), "Sendable")]
    internal static class CorpseCarrySnapshotPatch
    {
        private static bool Prefix(ZombieAgent __0, int __1, ref bool __2, ref bool __result)
        {
            if (!CorpseCarryRuntime.ShouldForceSnapshot(__0)) return true;
            __2 = false;
            __result = true;
            return false;
        }
    }

}
