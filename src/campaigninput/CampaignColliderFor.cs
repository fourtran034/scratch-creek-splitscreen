using System;
using System.Collections.Generic;
using System.Reflection;
using HarmonyLib;
using UnityEngine;

namespace ScratchCreek.LocalCoop {
    // ColliderFor walls block one survivor only ("BlockMarcus": Marcus may not go there yet, Tessa may). Stock does it
    // per machine: the wall's collider is switched on only on the machine whose local player it blocks. With both
    // survivors on one machine the wall followed the native seat and blocked both of them (or neither). In split-screen
    // the collider stays on for any one-survivor wall and the survivor it does not block ignores it.
    public sealed partial class CampaignInputBridge {
        static readonly FieldInfo ColliderForCollider = AccessTools.Field(typeof(ColliderFor), "thisCollider");
        static readonly HashSet<ColliderFor> colliderFors = new HashSet<ColliderFor>();
        float colliderForNext;
        Transform colliderForMarcus, colliderForTessa;
        Collider[] colliderForMarcusCols = new Collider[0], colliderForTessaCols = new Collider[0];
        bool colliderForLogged;

        void BindColliderFor(Harmony hooks, BindingFlags flags) {
            var update = AccessTools.DeclaredMethod(typeof(ColliderFor), "UpdateColliderState");
            if (update == null) { gateNotes.Add("collider-for: UpdateColliderState missing"); return; }
            hooks.Patch(update, postfix: new HarmonyMethod(typeof(CampaignInputBridge).GetMethod(nameof(ColliderForPostfix), flags)));
            var start = AccessTools.DeclaredMethod(typeof(ColliderFor), "Start");
            if (start != null) hooks.Patch(start, postfix: new HarmonyMethod(typeof(CampaignInputBridge).GetMethod(nameof(ColliderForPostfix), flags)));
        }

        static void ColliderForPostfix(ColliderFor __instance) {
            if (__instance == null) return;
            colliderFors.Add(__instance);
            if (SplitView.Present) self?.ApplyColliderFor(__instance);
        }

        static Collider[] SolidColliders(Transform actor) {
            if (actor == null) return new Collider[0];
            var list = new List<Collider>();
            foreach (var c in actor.GetComponentsInChildren<Collider>(true)) if (c != null && !c.isTrigger) list.Add(c);
            return list.ToArray();
        }

        void ApplyColliderFor(ColliderFor wall) {
            var col = ColliderForCollider?.GetValue(wall) as Collider;
            if (col == null || colliderForMarcusCols == null || colliderForTessaCols == null) return;
            var target = wall.colliderFor;
            if (target == ColliderFor.ColliderTarget.BlockNone) { col.enabled = false; return; }
            col.enabled = true;
            if (!col.gameObject.activeInHierarchy) return;
            bool ignoreMarcus = target == ColliderFor.ColliderTarget.BlockTessa;
            bool ignoreTessa = target == ColliderFor.ColliderTarget.BlockMarcus;
            foreach (var p in colliderForMarcusCols) if (p != null && p.gameObject.activeInHierarchy) Physics.IgnoreCollision(col, p, ignoreMarcus);
            foreach (var p in colliderForTessaCols) if (p != null && p.gameObject.activeInHierarchy) Physics.IgnoreCollision(col, p, ignoreTessa);
        }

        // From UpdateSplitView: refresh the survivors' colliders and re-apply (IgnoreCollision is lost whenever either
        // collider is deactivated, and the second actor can be respawned).
        void UpdateColliderFor(bool actors) {
            if (!actors || Time.unscaledTime < colliderForNext) return;
            colliderForNext = Time.unscaledTime + 0.5f;
            try {
                var gm = GameplayManager.Instance;
                if (gm == null) return;
                if (!ReferenceEquals(colliderForMarcus, gm.marcusTransfrom) || !ReferenceEquals(colliderForTessa, gm.tessaTransfrom)) {
                    colliderForMarcus = gm.marcusTransfrom; colliderForTessa = gm.tessaTransfrom;
                    colliderForMarcusCols = SolidColliders(colliderForMarcus);
                    colliderForTessaCols = SolidColliders(colliderForTessa);
                    colliderForLogged = false;
                }
                colliderFors.RemoveWhere(w => w == null);
                int one = 0;
                foreach (var w in colliderFors) {
                    ApplyColliderFor(w);
                    if (w.colliderFor == ColliderFor.ColliderTarget.BlockMarcus || w.colliderFor == ColliderFor.ColliderTarget.BlockTessa) one++;
                }
                if (!colliderForLogged) {
                    colliderForLogged = true;
                    Logger.LogInfo("ColliderFor walls per survivor: " + colliderFors.Count + " walls (" + one + " one-survivor), colliders M" +
                        colliderForMarcusCols.Length + "/T" + colliderForTessaCols.Length + ".");
                }
            } catch (Exception ex) { WarnOnce("ColliderFor walls failed: " + ex.Message); }
        }
    }
}
