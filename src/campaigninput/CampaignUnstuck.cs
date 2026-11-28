using System;
using System.Collections.Generic;
using System.Reflection;
using HarmonyLib;
using UnityEngine;

namespace ScratchCreek.LocalCoop {
    // Unstuck help (split-screen only, UnstuckHelp = true). Players report NPCs pinning them into a wall and furniture
    // (a fridge door, a cupboard) swallowing them so that only a restart helped. Invisible: when a player keeps pushing
    // the stick/keys for ~1.5 s, barely moves, AND their capsule really overlaps something that is not a wall (an NPC,
    // a moving door or other non-static collider), they are nudged 0.4-1.0 m to the nearest free spot on the same floor.
    // A spot is only taken if a ray from the body to it hits nothing (never through walls), the capsule fits there and
    // there is ground under it. Never while seated/hiding/in a coffin, paused, in a cutscene, with CanMove off, while
    // the camera is locked on a target, or while carrying something together. Walking into a plain wall never triggers
    // it (no overlap), so it cannot be used to skip geometry.
    public sealed partial class CampaignInputBridge {
        static BepInEx.Configuration.ConfigEntry<bool> unstuckHelp;
        static readonly FieldInfo FpcMoveDirField = AccessTools.Field(typeof(FirstPersonController), "moveDirection");
        static readonly FieldInfo FpcInCoffinField = AccessTools.Field(typeof(FirstPersonController), "inCoffin");
        static readonly FieldInfo FpcLockedLookField = AccessTools.Field(typeof(FirstPersonController), "isLookingAtLockedTarget");
        static readonly FieldInfo HandlerItemField = AccessTools.Field(typeof(InteractionHandler), "currentItem");

        sealed class StuckTrack {
            internal Vector3 last;
            internal bool hasLast;
            internal float pinned, cooldownUntil, nextProbe;
        }
        static readonly Dictionary<int, StuckTrack> stuckTracks = new Dictionary<int, StuckTrack>();
        static int unstuckCount;
        const float UnstuckAfterSeconds = 1.5f, UnstuckMinIntent = 0.6f, UnstuckMinPenetration = 0.03f;

        void BindUnstuck(Harmony hooks, BindingFlags flags) {
            unstuckHelp = Config.Bind("CampaignInput", "UnstuckHelp", true,
                "Split-screen: a player pinned inside an NPC or a moving object (pushing to move but not moving for ~1.5 s) is nudged to the nearest free spot. Never through walls, never while seated, hiding or in a cutscene. false = stock.");
            var update = AccessTools.DeclaredMethod(typeof(FirstPersonController), "Update", Type.EmptyTypes);
            if (update == null || FpcMoveDirField == null) { gateNotes.Add("unstuck: FirstPersonController.Update/moveDirection missing"); return; }
            hooks.Patch(update, postfix: new HarmonyMethod(typeof(CampaignInputBridge).GetMethod(nameof(UnstuckUpdatePostfix), flags)));
        }

        static void UnstuckUpdatePostfix(FirstPersonController __instance) {
            try {
                if (unstuckHelp == null || !unstuckHelp.Value || __instance == null || !__instance.IsOwner) return;
                int id = __instance.GetInstanceID();
                if (!stuckTracks.TryGetValue(id, out var tr)) { tr = new StuckTrack(); stuckTracks[id] = tr; }
                var pos = __instance.transform.position;
                float dt = Time.deltaTime;
                Vector3 prev = tr.last; bool had = tr.hasLast;
                tr.last = pos; tr.hasLast = true;
                if (!SplitView.Active || SplitView.Suspended || !had || dt <= 0f || dt > 0.25f || !UnstuckAllowed(__instance)) { tr.pinned = 0f; return; }
                var md = (Vector3)FpcMoveDirField.GetValue(__instance);
                float intent = new Vector2(md.x, md.z).magnitude;
                float moved = new Vector2(pos.x - prev.x, pos.z - prev.z).magnitude / dt;
                // A big jump means a teleport/respawn, not walking.
                if (moved > 20f) { tr.pinned = 0f; return; }
                if (intent < UnstuckMinIntent || moved > intent * 0.25f) { tr.pinned = Mathf.Max(0f, tr.pinned - dt * 2f); return; }
                tr.pinned += dt;
                float now = Time.time;
                if (tr.pinned < UnstuckAfterSeconds || now < tr.cooldownUntil || now < tr.nextProbe) return;
                tr.nextProbe = now + 0.25f;
                if (self != null && self.TryUnstuck(__instance, new Vector3(md.x, 0f, md.z), tr.pinned)) { tr.pinned = 0f; tr.cooldownUntil = now + 1.5f; }
            } catch (Exception ex) { self?.WarnOnce("Unstuck help failed: " + ex.Message); }
        }

        static bool UnstuckAllowed(FirstPersonController fpc) {
            if (!fpc.CanMove || fpc.IsPlayerPaused() || fpc.IsPlayerSitting() || fpc.IsSeatStateTransitioning()) return false;
            // Crouching is how players hide (the trailer in the last chapter): never move a crouched player.
            if (fpc.isCrouching) return false;
            var cc = fpc.characterController;
            if (cc == null || !cc.enabled) return false;
            if (FpcInCoffinField != null && FpcInCoffinField.GetValue(fpc) is bool coffin && coffin) return false;
            if (FpcLockedLookField != null && FpcLockedLookField.GetValue(fpc) is bool locked && locked) return false;
            var handler = fpc.GetComponent<InteractionHandler>();
            if (handler != null && HandlerItemField != null && HandlerItemField.GetValue(handler) is MultiGrabItemGrabber) return false;
            return true;
        }

        static readonly Collider[] unstuckHits = new Collider[24];
        static readonly List<Collider> unstuckIntruders = new List<Collider>();

        static bool OwnCollider(Collider c, Transform actor) => c == null || c.isTrigger || c.transform == actor || c.transform.IsChildOf(actor);

        // Carried/held items and other pickups are moved by players on purpose; they are not what pins someone.
        static bool PickupCollider(Collider c) =>
            c.GetComponentInParent<BaseItem>() != null || c.GetComponentInParent<MultiGrabItem>() != null;

        // The car and trailer: players stand in their door openings and the traffic collider on purpose
        // (getting out next to an open door), so they never count as "pinned".
        static bool VehicleCollider(Collider c) =>
            c.GetComponentInParent<CarControllerNetworked>() != null || c.GetComponentInParent<TrailerNetworked>() != null ||
            c.name.StartsWith("Traffic Collider", StringComparison.Ordinal);

        bool TryUnstuck(FirstPersonController fpc, Vector3 intent, float pinnedFor) {
            var cc = fpc.characterController;
            var actor = fpc.transform;
            float r = cc.radius, h = Mathf.Max(cc.height, r * 2f);
            Vector3 up = Vector3.up;
            Vector3 center = actor.TransformPoint(cc.center);
            Vector3 p1 = center + up * (h * 0.5f - r), p2 = center - up * (h * 0.5f - r);
            // Only something that reaches at least 3 cm into the capsule counts: a shrunken copy of the capsule
            // still overlaps it. A wall or floor the controller merely touches never does.
            // Use the current pose of moving doors, NPCs and other actors for the overlap check.
            Physics.SyncTransforms();
            int n = Physics.OverlapCapsuleNonAlloc(p1, p2, Mathf.Max(0.05f, r - UnstuckMinPenetration), unstuckHits, ~0, QueryTriggerInteraction.Ignore);
            unstuckIntruders.Clear();
            Vector3 push = Vector3.zero;
            string what = null;
            for (int i = 0; i < n; i++) {
                var c = unstuckHits[i];
                if (OwnCollider(c, actor) || PickupCollider(c) || VehicleCollider(c)) continue;
                if (c.GetType().Name == "TerrainCollider") continue;
                Vector3 dir = Vector3.zero; float dist = 0.1f;
                bool pen = false;
                try { pen = Physics.ComputePenetration(cc, actor.position, actor.rotation, c, c.transform.position, c.transform.rotation, out dir, out dist); } catch { pen = false; }
                if (!pen) {
                    Vector3 cp = c.ClosestPoint(center);
                    dir = center - cp; dir.y = 0f; dist = 0.1f;
                    dir = dir.sqrMagnitude > 1e-6f ? dir.normalized : Vector3.zero;
                }
                unstuckIntruders.Add(c);
                push += new Vector3(dir.x, 0f, dir.z) * dist;
                if (what == null) what = c.name + (c.attachedRigidbody != null ? " (rb)" : "");
            }
            if (unstuckIntruders.Count == 0) return false;
            Vector3 away = push.sqrMagnitude > 1e-6f ? push.normalized : (intent.sqrMagnitude > 1e-6f ? -intent.normalized : -actor.forward);
            Vector3 want = intent.sqrMagnitude > 1e-6f ? intent.normalized : away;
            var dirs = new List<Vector3> { away, want };
            foreach (float a in new[] { 45f, -45f, 90f, -90f, 135f, -135f, 180f }) dirs.Add(Quaternion.AngleAxis(a, up) * away);
            foreach (float d in new[] { 0.4f, 0.7f, 1.0f }) {
                foreach (var dir in dirs) {
                    if (FreeSpot(fpc, actor.position, dir, d, out var spot)) {
                        cc.enabled = false;
                        actor.position = spot;
                        FpcMoveDirField.SetValue(fpc, Vector3.zero);
                        Physics.SyncTransforms();
                        cc.enabled = true;
                        unstuckCount++;
                        Logger.LogInfo("Unstuck help: " + fpc.name + " pinned " + pinnedFor.ToString("0.0") + " s inside " + what +
                                       " -> moved " + d.ToString("0.0") + " m to " + spot.ToString("0.00") + " (" + unstuckCount + " this session).");
                        return true;
                    }
                }
            }
            WarnOnce("Unstuck help: " + fpc.name + " pinned inside " + what + " but no free spot within 1 m on this floor - left as is.");
            return false;
        }

        bool FreeSpot(FirstPersonController fpc, Vector3 from, Vector3 dir, float dist, out Vector3 spot) {
            spot = default;
            var cc = fpc.characterController;
            var actor = fpc.transform;
            float r = cc.radius, h = Mathf.Max(cc.height, r * 2f);
            Vector3 target = from + dir * dist;
            // 1. Never through a wall: the straight path from the body to the spot (knee and chest height) must be clear
            //    of everything except what pins the player.
            foreach (float y in new[] { 0.45f, Mathf.Min(1.2f, h * 0.75f) }) {
                Vector3 a = from + Vector3.up * y;
                foreach (var hit in Physics.RaycastAll(a, dir, dist + r, ~0, QueryTriggerInteraction.Ignore)) {
                    if (OwnCollider(hit.collider, actor) || unstuckIntruders.Contains(hit.collider)) continue;
                    return false;
                }
            }
            // 2. Ground under the spot, on the same floor (no drops or climbs).
            if (!Physics.Raycast(target + Vector3.up * 0.6f, Vector3.down, out var ground, 1.4f, ~0, QueryTriggerInteraction.Ignore)) return false;
            if (OwnCollider(ground.collider, actor) || Mathf.Abs(ground.point.y - from.y) > 0.45f) return false;
            target.y = ground.point.y + 0.03f;
            // 3. The capsule fits there (nothing at all overlaps it, pinning objects included).
            Vector3 c = target + actor.rotation * cc.center;
            Vector3 p1 = c + Vector3.up * (h * 0.5f - r), p2 = c - Vector3.up * (h * 0.5f - r) + Vector3.up * 0.06f;
            Physics.SyncTransforms(); // same safety sync as the main detection query above.
            int n = Physics.OverlapCapsuleNonAlloc(p1, p2, r * 0.95f, unstuckHits, ~0, QueryTriggerInteraction.Ignore);
            for (int i = 0; i < n; i++) if (!OwnCollider(unstuckHits[i], actor)) return false;
            spot = target;
            return true;
        }
    }
}
