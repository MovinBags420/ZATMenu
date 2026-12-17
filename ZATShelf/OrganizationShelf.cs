using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Reflection;
using HarmonyLib;
using Il2CppInterop.Runtime.InteropTypes.Arrays;
using SteamTemplate.Gameplay;
using SteamTemplate.Gameplay.Building;
using SteamTemplate.Gameplay.Crafting;
using SteamTemplate.Gameplay.Interaction;
using SteamTemplate.Gameplay.Inventory;
using SteamTemplate.Gameplay.Player;
using UnityEngine;

namespace ZATShelf
{
    internal static class ShelfData
    {
        public const int PieceId = 9001;

        // 8 crate slots (4 shelf tiers x 2 slots) in OrganizationShelf local space (Unity Y-up).
        public static readonly Vector3[] LocalSlots = new[]
        {
            new Vector3(0f, 0.116f, -0.548f),
            new Vector3(0f, 0.116f,  0.548f),
            new Vector3(0f, 0.856f, -0.548f),
            new Vector3(0f, 0.856f,  0.548f),
            new Vector3(0f, 1.509f, -0.548f),
            new Vector3(0f, 1.509f,  0.548f),
            new Vector3(0f, 2.191f, -0.548f),
            new Vector3(0f, 2.191f,  0.548f),
        };

        private static BuildPieceDefinition _def;
        private static Mesh _mesh;
        private static Material _mat;
        private static GameObject _visualPrefab;

        public static BuildPieceDefinition Definition => _def;

        public static Mesh GetMesh()
        {
            if (_mesh != null) return _mesh;
            try
            {
                var asm = Assembly.GetExecutingAssembly();
                using var stream = asm.GetManifestResourceStream("ZATShelf.models.OrganizationShelf.obj");
                if (stream == null)
                {
                    Plugin.Logger.LogError("[OrgShelf] Embedded OrganizationShelf.obj not found.");
                    return null;
                }
                using var reader = new StreamReader(stream);
                _mesh = ObjLoader.Parse(reader.ReadToEnd(), "OrganizationShelf");
                _mesh.hideFlags = HideFlags.DontUnloadUnusedAsset;
                Plugin.Logger.LogInfo("[OrgShelf] Loaded OrganizationShelf mesh: " + _mesh.vertexCount + " verts");
            }
            catch (Exception e)
            {
                Plugin.Logger.LogError("[OrgShelf] Mesh load failed: " + e);
            }
            return _mesh;
        }

        public static Material GetMaterial()
        {
            if (_mat != null) return _mat;
            var shader = Shader.Find("Universal Render Pipeline/Lit")
                      ?? Shader.Find("Standard")
                      ?? Shader.Find("Sprites/Default");
            _mat = new Material(shader);
            _mat.color = new Color(0.45f, 0.42f, 0.38f, 1f);
            _mat.hideFlags = HideFlags.DontUnloadUnusedAsset;
            return _mat;
        }

        public static void EnsureRegistered(BuildCatalog catalog)
        {
            if (catalog == null || catalog.Pieces == null) return;
            for (int i = 0; i < catalog.Pieces.Count; i++)
            {
                var p = catalog.Pieces[i];
                if (p != null && p.PieceId == PieceId)
                {
                    _def = p;
                    return;
                }
            }

            // Borrow NetworkPrefab + Icon from existing Storage / Structure pieces so Netcode recognizes it.
            BuildPieceDefinition structureTemplate = null;
            BuildPieceDefinition storageTemplate = null;
            for (int i = 0; i < catalog.Pieces.Count; i++)
            {
                var p = catalog.Pieces[i];
                if (p == null) continue;
                if (structureTemplate == null && p.Function == BuildFunction.Structure && p.NetworkPrefab != null)
                    structureTemplate = p;
                if (storageTemplate == null && p.Function == BuildFunction.Storage)
                    storageTemplate = p;
            }

            if (structureTemplate == null)
            {
                Plugin.Logger.LogWarning("[OrgShelf] No Structure NetworkPrefab template found yet.");
                return;
            }

            var def = ScriptableObject.CreateInstance<BuildPieceDefinition>();
            def.hideFlags = HideFlags.DontUnloadUnusedAsset;
            def.name = "BP_OrganizationShelf";
            def.PieceId = PieceId;
            def._displayName = "Organization Shelf";
            def._description = "4-tier metal & wood shelf. Holds up to 8 Storage Crates.";
            def.Icon = storageTemplate != null ? storageTemplate.Icon : structureTemplate.Icon;
            def.Category = BuildCategory.Storage;
            def.Function = BuildFunction.Structure;
            def.Placement = PlacementMode.Free;
            def.NetworkPrefab = structureTemplate.NetworkPrefab;
            def.Visual = GetOrCreateVisualPrefab();
            def.VisualOffset = Vector3.zero;
            def.VisualEuler = Vector3.zero;
            def.VisualScale = 1f;
            def.FootprintSize = new Vector3(0.789f, 2.837f, 2.518f);
            def.FootprintCenter = new Vector3(0f, 1.4185f, 0f);
            def.Tools = ToolTag.Screwdriver;
            def.BuildSeconds = 4f;
            def.Xp = 25f;
            def.NoiseRadius = 10f;
            def.RefundFraction = 0.5f;
            def.MaxHealth = 600f;
            def.AllowOutsideBase = true;
            def.BlocksNavMesh = true;
            def.BarricadeTier = 1;

            var costList = new List<RecipeItem>();
            AddCost(costList, 105, 8);  // IT_ScrapMetal
            AddCost(costList, 31, 6);   // IT_Plank
            AddCost(costList, 101, 12); // IT_Screws
            def.Cost = new Il2CppReferenceArray<RecipeItem>(costList.ToArray());

            catalog.Pieces.Add(def);
            _def = def;
            Plugin.Logger.LogInfo("[OrgShelf] Registered BP_OrganizationShelf (PieceId=" + PieceId + ", Tool=Screwdriver).");
        }

        private static void AddCost(List<RecipeItem> list, int itemId, int count)
        {
            var item = ItemDatabase.Resolve(itemId);
            if (item == null)
            {
                Plugin.Logger.LogWarning("[OrgShelf] ItemDatabase.Resolve(" + itemId + ") returned null.");
                return;
            }
            list.Add(new RecipeItem { Item = item, Count = count });
        }

        private static GameObject GetOrCreateVisualPrefab()
        {
            if (_visualPrefab != null) return _visualPrefab;
            var vis = CreateVisualObject(forGhost: true);
            if (vis == null) return null;

            var holder = new GameObject("OrganizationShelf_PrefabHolder");
            holder.SetActive(false);
            holder.hideFlags = HideFlags.HideAndDontSave;
            UnityEngine.Object.DontDestroyOnLoad(holder);

            vis.name = "OrganizationShelf_VisualPrefab";
            vis.SetActive(true);
            vis.transform.SetParent(holder.transform, false);
            _visualPrefab = vis;
            return _visualPrefab;
        }

        public static GameObject CreateVisualObject(bool forGhost)
        {
            var mesh = GetMesh();
            if (mesh == null) return null;

            var go = new GameObject("OrganizationShelf_Visual");
            var mf = go.AddComponent<MeshFilter>();
            mf.sharedMesh = mesh;
            var mr = go.AddComponent<MeshRenderer>();
            mr.sharedMaterial = GetMaterial();

            if (!forGhost)
            {
                // Add thin deck colliders for raycast/visuals; main HullCollider handles physics.
                var col = go.AddComponent<MeshCollider>();
                col.sharedMesh = mesh;
            }
            return go;
        }

        public static bool TrySnapCrateToShelf(Ray ray, float maxReach, BuildPiece ignorePiece, out Vector3 snapPos, out Quaternion snapRot)
        {
            snapPos = Vector3.zero;
            snapRot = Quaternion.identity;

            var all = BuildPiece.All?.TryCast<Il2CppSystem.Collections.Generic.List<BuildPiece>>();
            if (all == null) return false;

            float bestRayDist = maxReach;
            BuildPiece hitShelf = null;
            Vector3 hitPoint = Vector3.zero;

            for (int i = 0; i < all.Count; i++)
            {
                var bp = all[i];
                if (bp == null || bp.PieceId != PieceId || bp.IsBroken) continue;

                // Ray-OBB test in shelf local space
                var tr = bp.transform;
                Vector3 localOrigin = tr.InverseTransformPoint(ray.origin);
                Vector3 localDir = tr.InverseTransformDirection(ray.direction);
                var bounds = new Bounds(new Vector3(0f, 1.4185f, 0f), new Vector3(0.85f, 2.86f, 2.56f));
                if (bounds.IntersectRay(new Ray(localOrigin, localDir), out float dist) && dist >= 0f && dist < bestRayDist)
                {
                    bestRayDist = dist;
                    hitShelf = bp;
                    hitPoint = ray.origin + ray.direction * dist;
                }
            }

            if (hitShelf == null) return false;

            // Find closest unoccupied slot on the hit shelf
            float bestSlotDist = float.MaxValue;
            Vector3 bestWorldPos = Vector3.zero;
            bool found = false;

            for (int s = 0; s < LocalSlots.Length; s++)
            {
                Vector3 worldSlot = hitShelf.transform.TransformPoint(LocalSlots[s]);
                if (IsSlotOccupied(worldSlot, ignorePiece)) continue;

                float d = Vector3.Distance(hitPoint, worldSlot);
                if (d < bestSlotDist)
                {
                    bestSlotDist = d;
                    bestWorldPos = worldSlot;
                    found = true;
                }
            }

            if (!found) return false;

            snapPos = bestWorldPos;
            snapRot = hitShelf.transform.rotation * Quaternion.Euler(0f, 90f, 0f);
            return true;
        }

        public static bool TrySnapCrateToPosition(Vector3 position, BuildPiece ignorePiece, out Vector3 snapPos, out Quaternion snapRot, out BuildPiece snapShelf)
        {
            snapPos = Vector3.zero;
            snapRot = Quaternion.identity;
            snapShelf = null;

            var all = BuildPiece.All?.TryCast<Il2CppSystem.Collections.Generic.List<BuildPiece>>();
            if (all == null) return false;

            const float slotTolerance = 0.3f;
            float bestDistance = slotTolerance;
            bool found = false;

            for (int i = 0; i < all.Count; i++)
            {
                var shelf = all[i];
                if (shelf == null || shelf.PieceId != PieceId || shelf.IsBroken) continue;

                for (int s = 0; s < LocalSlots.Length; s++)
                {
                    Vector3 worldSlot = shelf.transform.TransformPoint(LocalSlots[s]);
                    if (IsSlotOccupied(worldSlot, ignorePiece)) continue;

                    float distance = Vector3.Distance(position, worldSlot);
                    if (distance > bestDistance) continue;

                    bestDistance = distance;
                    snapPos = worldSlot;
                    snapRot = shelf.transform.rotation * Quaternion.Euler(0f, 90f, 0f);
                    snapShelf = shelf;
                    found = true;
                }
            }

            return found;
        }

        public static BuildPiece FindStorageCrateAimedAt(BuildPiece shelf, Vector3 rayOrigin, Vector3 rayDirection, float maxReach, out float hitDistance)
        {
            hitDistance = 0f;
            if (shelf == null || shelf.PieceId != PieceId || shelf.IsBroken) return null;

            var all = BuildPiece.All?.TryCast<Il2CppSystem.Collections.Generic.List<BuildPiece>>();
            if (all == null) return null;

            float bestDistance = maxReach;
            BuildPiece best = null;
            for (int i = 0; i < all.Count; i++)
            {
                var crate = all[i];
                if (crate == null || crate.IsBroken || crate.Definition == null ||
                    crate.Definition.Function != BuildFunction.Storage)
                    continue;

                bool belongsToShelf = false;
                for (int s = 0; s < LocalSlots.Length; s++)
                {
                    Vector3 slot = shelf.transform.TransformPoint(LocalSlots[s]);
                    if (Vector3.Distance(crate.transform.position, slot) <= 0.35f)
                    {
                        belongsToShelf = true;
                        break;
                    }
                }
                if (!belongsToShelf) continue;

                var crateTransform = crate.transform;
                Vector3 localOrigin = crateTransform.InverseTransformPoint(rayOrigin);
                Vector3 localDirection = crateTransform.InverseTransformPoint(rayOrigin + rayDirection) - localOrigin;
                float localScale = localDirection.magnitude;
                if (localScale <= 0f) continue;

                var localBounds = new Bounds(crate.Definition.FootprintCenter, crate.Definition.FootprintSize);
                if (!localBounds.IntersectRay(new Ray(localOrigin, localDirection / localScale), out float localDistance))
                    continue;

                float worldDistance = localDistance / localScale;
                if (worldDistance < 0f || worldDistance > maxReach || worldDistance >= bestDistance) continue;

                bestDistance = worldDistance;
                best = crate;
            }

            if (best != null) hitDistance = bestDistance;
            return best;
        }

        private static bool IsSlotOccupied(Vector3 worldSlot, BuildPiece ignorePiece)
        {
            var all = BuildPiece.All?.TryCast<Il2CppSystem.Collections.Generic.List<BuildPiece>>();
            if (all == null) return false;
            for (int i = 0; i < all.Count; i++)
            {
                var bp = all[i];
                if (bp == null || bp.IsBroken || bp.Pointer == (ignorePiece != null ? ignorePiece.Pointer : IntPtr.Zero))
                    continue;
                if (bp.Definition != null && bp.Definition.Function == BuildFunction.Storage)
                {
                    if (Vector3.Distance(bp.transform.position, worldSlot) < 0.35f)
                        return true;
                }
            }
            return false;
        }
    }

    [HarmonyPatch(typeof(BuildNetwork), "ServerValidate")]
    internal static class ShelfServerValidatePatch
    {
        private struct ValidationState
        {
            public Vector3 SlotPosition;
            public Quaternion SlotRotation;
            public BuildPiece Shelf;
            public BuildPiece PreviousIgnorePiece;
        }

        static void Prefix(BuildPieceDefinition __0, ref Vector3 __3, out ValidationState __state)
        {
            __state = new ValidationState { PreviousIgnorePiece = BuildGeometry.IgnorePiece };
            if (__0 == null || __0.Function != BuildFunction.Storage) return;

            if (!ShelfData.TrySnapCrateToPosition(__3, null, out var pos, out var rot, out var shelf)) return;

            __state.SlotPosition = pos;
            __state.SlotRotation = rot;
            __state.Shelf = shelf;
            BuildGeometry.IgnorePiece = shelf;
        }

        static void Postfix(BuildPieceDefinition __0, ref Vector3 __3, ref float __4, ref string __6, ValidationState __state, ref bool __result)
        {
            BuildGeometry.IgnorePiece = __state.PreviousIgnorePiece;
            if (__state.Shelf == null || __0 == null || __0.Function != BuildFunction.Storage) return;

            if (!__result)
            {
                if (string.IsNullOrEmpty(__6) ||
                    (__6.IndexOf("ground", StringComparison.OrdinalIgnoreCase) < 0 &&
                     __6.IndexOf("slope", StringComparison.OrdinalIgnoreCase) < 0 &&
                     __6.IndexOf("support", StringComparison.OrdinalIgnoreCase) < 0 &&
                     __6.IndexOf("stability", StringComparison.OrdinalIgnoreCase) < 0))
                    return;

                __6 = null;
                __result = true;
            }

            __3 = __state.SlotPosition;
            __4 = __state.SlotRotation.eulerAngles.y;
        }
    }

    [HarmonyPatch(typeof(StructuralIntegrity), "WouldBeSupported")]
    internal static class ShelfWouldBeSupportedPatch
    {
        static void Postfix(BuildPieceDefinition __0, Vector3 __3, ref bool __result)
        {
            if (__0 == null || __0.Function != BuildFunction.Storage) return;
            if (ShelfData.TrySnapCrateToPosition(__3, null, out _, out _, out _))
                __result = true;
        }
    }

    [HarmonyPatch(typeof(StructuralIntegrity), "StabilityForGhost")]
    internal static class ShelfGhostStabilityPatch
    {
        static void Postfix(BuildPieceDefinition __0, Vector3 __1, ref float __result)
        {
            if (__0 == null || __0.Function != BuildFunction.Storage) return;
            if (ShelfData.TrySnapCrateToPosition(__1, null, out _, out _, out _))
                __result = 1f;
        }
    }

    [HarmonyPatch(typeof(PlayerInteractor), "FindTarget")]
    internal static class ShelfStorageInteractionTargetPatch
    {
        private const float PlayerInteractionReach = 2.2f;
        private const int PlayerInteractorMask = -22789;

        static void Postfix(PlayerInteractor __instance, ref IInteractable __result)
        {
            if (__instance == null)
            {
                ShelfTargetHighlight.Hide();
                return;
            }

            var cam = __instance.CameraTransform;
            if (cam == null)
            {
                ShelfTargetHighlight.Hide();
                return;
            }

            var aimRay = new Ray(cam.position, cam.forward);
            var playerController = __instance.GetComponentInParent<PlayerController>();
            if (playerController != null && playerController.CameraRig != null && !playerController.CameraRig.FirstPerson)
            {
                var renderCamera = Camera.main;
                if (renderCamera != null)
                    aimRay = renderCamera.ViewportPointToRay(new Vector3(0.5f, 0.5f, 0f));
            }

            var playerTransform = __instance.Player != null ? __instance.Player : __instance.transform;
            Vector3 playerPosition = playerTransform.position;
            float maxReach = PlayerInteractionReach;
            float rayReach = Vector3.Distance(aimRay.origin, playerPosition) + maxReach + 0.1f;
            var pieces = BuildPiece.All?.TryCast<Il2CppSystem.Collections.Generic.List<BuildPiece>>();
            BuildPiece nearbyShelf = null;
            float nearestShelfDistance = 10f;
            if (pieces != null)
            {
                for (int i = 0; i < pieces.Count; i++)
                {
                    var piece = pieces[i];
                    if (piece == null || piece.PieceId != ShelfData.PieceId || piece.IsBroken) continue;
                    float distance = Vector3.Distance(aimRay.origin, piece.transform.position);
                    if (distance < nearestShelfDistance)
                    {
                        nearestShelfDistance = distance;
                        nearbyShelf = piece;
                    }
                }
            }

            if (nearbyShelf == null)
            {
                ShelfTargetHighlight.Hide();
                return;
            }

            var crate = ShelfData.FindStorageCrateAimedAt(nearbyShelf, aimRay.origin, aimRay.direction, rayReach, out float hitDistance);
            bool clearLine = crate != null &&
                IsWithinPlayerReach(playerPosition, crate, maxReach) &&
                HasClearLineToCrate(aimRay.origin, aimRay.direction, hitDistance, nearbyShelf, crate);
            var crateInteractable = clearLine ? crate.TryCast<IInteractable>() : null;
            if (crateInteractable == null)
            {
                ShelfTargetHighlight.Hide();
                return;
            }

            __result = crateInteractable;
            ShelfTargetHighlight.Show(crate);
        }

        private static bool IsWithinPlayerReach(Vector3 playerPosition, BuildPiece crate, float maxReach)
        {
            var bounds = new Bounds(crate.Definition.FootprintCenter, crate.Definition.FootprintSize);
            Vector3 closestPoint = crate.transform.TransformPoint(bounds.ClosestPoint(crate.transform.InverseTransformPoint(playerPosition)));
            return Vector3.Distance(playerPosition, closestPoint) <= maxReach + 0.05f;
        }

        private static bool HasClearLineToCrate(Vector3 rayOrigin, Vector3 rayDirection, float hitDistance, BuildPiece shelf, BuildPiece crate)
        {
            var target = rayOrigin + rayDirection * hitDistance;
            if (!Physics.Linecast(rayOrigin, target, out var hit, PlayerInteractorMask, QueryTriggerInteraction.Ignore))
                return true;

            var hitPiece = hit.collider != null ? hit.collider.GetComponentInParent<BuildPiece>() : null;
            return hitPiece == shelf || hitPiece == crate;
        }
    }

    internal static class ShelfTargetHighlight
    {
        private static readonly Color HighlightColor = new Color(1f, 0.82f, 0.12f, 1f);
        private static readonly LineRenderer[] Edges = new LineRenderer[12];
        private static GameObject _root;
        private static Material _material;
        private static BuildPiece _target;
        private static bool _shaderErrorLogged;

        public static void Show(BuildPiece crate)
        {
            if (crate == null || crate.Definition == null || !EnsureCreated())
            {
                Hide();
                return;
            }

            if (_target != crate)
            {
                _root.transform.SetParent(crate.transform, false);
                _root.transform.localPosition = Vector3.zero;
                _root.transform.localRotation = Quaternion.identity;
                _root.transform.localScale = Vector3.one;
                _target = crate;
                UpdateBounds(crate.Definition);
            }

            int layer = crate.gameObject.layer;
            for (int i = 0; i < Edges.Length; i++)
                Edges[i].gameObject.layer = layer;
            _root.SetActive(true);
        }

        public static void Hide()
        {
            if (_root != null) _root.SetActive(false);
            _target = null;
        }

        private static bool EnsureCreated()
        {
            if (_root != null) return true;

            var shader = Shader.Find("Sprites/Default");
            if (shader == null)
            {
                if (!_shaderErrorLogged)
                {
                    Plugin.Logger.LogError("[OrgShelf] Could not find a shader for the storage target highlight.");
                    _shaderErrorLogged = true;
                }
                return false;
            }

            _material = new Material(shader);
            _material.color = HighlightColor;
            _material.hideFlags = HideFlags.DontUnloadUnusedAsset;

            _root = new GameObject("OrganizationShelf_TargetHighlight");
            _root.SetActive(false);
            for (int i = 0; i < Edges.Length; i++)
            {
                var edgeObject = new GameObject("Edge");
                edgeObject.transform.SetParent(_root.transform, false);
                var edge = edgeObject.AddComponent<LineRenderer>();
                edge.useWorldSpace = false;
                edge.positionCount = 2;
                edge.startWidth = 0.025f;
                edge.endWidth = 0.025f;
                edge.startColor = HighlightColor;
                edge.endColor = HighlightColor;
                edge.sharedMaterial = _material;
                Edges[i] = edge;
            }

            return true;
        }

        private static void UpdateBounds(BuildPieceDefinition definition)
        {
            Vector3 half = definition.FootprintSize * 0.5f + Vector3.one * 0.025f;
            Vector3 center = definition.FootprintCenter;
            var corners = new Vector3[8];
            for (int i = 0; i < corners.Length; i++)
            {
                corners[i] = center + new Vector3(
                    (i & 1) == 0 ? -half.x : half.x,
                    (i & 2) == 0 ? -half.y : half.y,
                    (i & 4) == 0 ? -half.z : half.z);
            }

            int edgeIndex = 0;
            for (int i = 0; i < corners.Length; i++)
            {
                for (int axis = 0; axis < 3; axis++)
                {
                    int neighbor = i ^ (1 << axis);
                    if (i >= neighbor) continue;
                    Edges[edgeIndex].SetPosition(0, corners[i]);
                    Edges[edgeIndex].SetPosition(1, corners[neighbor]);
                    edgeIndex++;
                }
            }
        }
    }

    internal static class ObjLoader
    {
        public static Mesh Parse(string objText, string name)
        {
            var rawVerts = new List<Vector3>();
            var rawNorms = new List<Vector3>();
            var rawUvs = new List<Vector2>();

            var verts = new List<Vector3>();
            var norms = new List<Vector3>();
            var uvs = new List<Vector2>();
            var tris = new List<int>();
            var cache = new Dictionary<string, int>();

            using var sr = new StringReader(objText);
            string line;
            while ((line = sr.ReadLine()) != null)
            {
                line = line.Trim();
                if (line.Length == 0 || line[0] == '#') continue;
                var parts = line.Split((char[])null, StringSplitOptions.RemoveEmptyEntries);
                if (parts.Length == 0) continue;

                switch (parts[0])
                {
                    case "v" when parts.Length >= 4:
                        // Flip X for right-handed OBJ -> Unity left-handed
                        rawVerts.Add(new Vector3(-F(parts[1]), F(parts[2]), F(parts[3])));
                        break;
                    case "vn" when parts.Length >= 4:
                        rawNorms.Add(new Vector3(-F(parts[1]), F(parts[2]), F(parts[3])));
                        break;
                    case "vt" when parts.Length >= 3:
                        rawUvs.Add(new Vector2(F(parts[1]), F(parts[2])));
                        break;
                    case "f" when parts.Length >= 4:
                        int i0 = GetVert(parts[1], rawVerts, rawNorms, rawUvs, verts, norms, uvs, cache);
                        for (int k = 2; k < parts.Length - 1; k++)
                        {
                            int i1 = GetVert(parts[k], rawVerts, rawNorms, rawUvs, verts, norms, uvs, cache);
                            int i2 = GetVert(parts[k + 1], rawVerts, rawNorms, rawUvs, verts, norms, uvs, cache);
                            // Reverse winding to match X flip
                            tris.Add(i0);
                            tris.Add(i2);
                            tris.Add(i1);
                        }
                        break;
                }
            }

            var m = new Mesh { name = name };
            m.SetVertices(verts.ToArray());
            if (norms.Count == verts.Count) m.SetNormals(norms.ToArray());
            if (uvs.Count == verts.Count) m.SetUVs(0, uvs.ToArray());
            m.SetTriangles(tris.ToArray(), 0);
            if (norms.Count != verts.Count) m.RecalculateNormals();
            m.RecalculateBounds();
            return m;
        }

        private static float F(string s) => float.Parse(s, CultureInfo.InvariantCulture);

        private static int GetVert(
            string token,
            List<Vector3> rv, List<Vector3> rn, List<Vector2> ru,
            List<Vector3> ov, List<Vector3> on, List<Vector2> ou,
            Dictionary<string, int> cache)
        {
            if (cache.TryGetValue(token, out int idx)) return idx;
            var segs = token.Split('/');
            int vi = int.Parse(segs[0], CultureInfo.InvariantCulture) - 1;
            int ti = (segs.Length > 1 && segs[1].Length > 0) ? int.Parse(segs[1], CultureInfo.InvariantCulture) - 1 : -1;
            int ni = (segs.Length > 2 && segs[2].Length > 0) ? int.Parse(segs[2], CultureInfo.InvariantCulture) - 1 : -1;

            idx = ov.Count;
            ov.Add(vi >= 0 && vi < rv.Count ? rv[vi] : Vector3.zero);
            ou.Add(ti >= 0 && ti < ru.Count ? ru[ti] : Vector2.zero);
            on.Add(ni >= 0 && ni < rn.Count ? rn[ni] : Vector3.up);
            cache[token] = idx;
            return idx;
        }
    }

    [HarmonyPatch(typeof(BuildCatalog), "get_Active")]
    internal static class ShelfCatalogPatch
    {
        static void Postfix(BuildCatalog __result)
        {
            if (__result != null) ShelfData.EnsureRegistered(__result);
        }
    }

    [HarmonyPatch(typeof(BuildPiece), "BuildVisual")]
    internal static class ShelfVisualPatch
    {
        static void Postfix(BuildPiece __instance)
        {
            if (__instance == null || __instance.PieceId != ShelfData.PieceId) return;
            var root = __instance.VisualRoot != null ? __instance.VisualRoot : __instance.transform;

            for (int i = root.childCount - 1; i >= 0; i--)
            {
                var ch = root.GetChild(i);
                if (ch.name != BuildPiece.HullName && ch.name != BuildPiece.BlockerName)
                    UnityEngine.Object.Destroy(ch.gameObject);
            }

            var vis = ShelfData.CreateVisualObject(forGhost: false);
            if (vis != null)
            {
                vis.transform.SetParent(root, false);
                vis.layer = __instance.gameObject.layer;
            }
        }
    }

    [HarmonyPatch(typeof(BuildMode), "BuildGhost")]
    internal static class ShelfGhostPatch
    {
        static void Postfix(BuildMode __instance)
        {
            if (__instance == null || __instance._def == null || __instance._def.PieceId != ShelfData.PieceId) return;
            if (__instance._ghostModel == null) return;

            for (int i = __instance._ghostModel.childCount - 1; i >= 0; i--)
                UnityEngine.Object.Destroy(__instance._ghostModel.GetChild(i).gameObject);

            var vis = ShelfData.CreateVisualObject(forGhost: true);
            if (vis != null)
                vis.transform.SetParent(__instance._ghostModel, false);
        }
    }

    [HarmonyPatch(typeof(BuildMode), "PoseFree")]
    internal static class ShelfPoseFreePatch
    {
        static void Postfix(BuildMode __instance, Ray __0, ref string __2, ref bool __result)
        {
            if (__instance == null || __instance._def == null) return;
            if (__instance._def.Function != BuildFunction.Storage) return;

            if (ShelfData.TrySnapCrateToShelf(__0, __instance._reach > 0f ? __instance._reach : 6f, null, out var pos, out var rot))
            {
                __instance._ghostPos = pos;
                __instance._ghostRot = rot;
                __instance._ghostPosOk = true;
                __2 = null;
                __result = true;
            }
        }
    }

    [HarmonyPatch(typeof(BuildMode), "PoseMoveMagnet")]
    internal static class ShelfPoseMovePatch
    {
        static void Postfix(BuildMode __instance, ref bool __1, ref string __2, ref bool __result)
        {
            if (__instance == null || __instance._moving == null || __instance._moving.Definition == null) return;
            if (__instance._moving.Definition.Function != BuildFunction.Storage) return;

            var cam = Camera.main;
            if (cam == null) return;
            var ray = cam.ViewportPointToRay(new Vector3(0.5f, 0.5f, 0f));
            if (ShelfData.TrySnapCrateToShelf(ray, __instance._reach > 0f ? __instance._reach : 6f, __instance._moving, out var pos, out var rot))
            {
                __instance._ghostPos = pos;
                __instance._ghostRot = rot;
                __instance._ghostPosOk = true;
                __1 = true;
                __2 = null;
                __result = true;
            }
        }
    }
}
