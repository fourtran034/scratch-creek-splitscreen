using System;
using System.Collections;
using System.Collections.Generic;
using System.Reflection;
using HarmonyLib;
using UnityEngine;

namespace ScratchCreek.LocalCoop {
    // Chapter 7 porch: walking into the "look at the host" trigger zooms the camera on him. Stock runs it once per PC
    // (for the local player) and then unsubscribes; in split the first of the two to arrive zoomed the FIRST seat's
    // camera (cached local controller) and the other player never got the zoom. Here every player who walks in gets
    // the zoom on their own camera; the one-off effects (sound, blocker, the truck counter) run once, as stock.
    public sealed partial class CampaignInputBridge {
        static readonly FieldInfo BillNpcField = AccessTools.Field(typeof(GameplayManagerBillsHouse), "billNPC");
        static readonly FieldInfo BillBlockerField = AccessTools.Field(typeof(GameplayManagerBillsHouse), "blocker");
        static readonly FieldInfo BillLocalZoomField = AccessTools.Field(typeof(GameplayManagerBillsHouse), "localPlayerTriggeredZoom");
        static readonly MethodInfo BillProtectWaitMethod = AccessTools.Method(typeof(GameplayManagerBillsHouse), "DisableBillProtectColliderWait");
        static readonly MethodInfo BillZoomCountMethod = AccessTools.Method(typeof(GameplayManagerBillsHouse), "IncrementZoomCountServerRpc");
        static readonly HashSet<FirstPersonController> billZoomed = new HashSet<FirstPersonController>();

        void BindBillZoom(Harmony hooks, BindingFlags flags) {
            var t = typeof(GameplayManagerBillsHouse);
            var m = AccessTools.DeclaredMethod(t, "ZoomOnBillTriggerEvents_OnTriggered", new[] { typeof(Collider) });
            var reset = AccessTools.DeclaredMethod(t, "Reset", Type.EmptyTypes);
            if (m == null || BillNpcField == null) { gateNotes.Add("bill zoom: trigger handler missing"); return; }
            hooks.Patch(m, prefix: new HarmonyMethod(typeof(CampaignInputBridge).GetMethod(nameof(BillZoomPrefix), flags)));
            if (reset != null) hooks.Patch(reset, postfix: new HarmonyMethod(typeof(CampaignInputBridge).GetMethod(nameof(BillZoomResetPostfix), flags)));
        }

        static bool BillZoomPrefix(GameplayManagerBillsHouse __instance, Collider collider) {
            if (!SplitView.Present || __instance == null) return true;
            try {
                if (collider == null || !collider.TryGetComponent<FirstPersonController>(out var fpc)) return false;
                var gm = (GameplayManager)__instance;
                bool isActor = (gm.marcusTransfrom != null && fpc.transform == gm.marcusTransfrom) || (gm.tessaTransfrom != null && fpc.transform == gm.tessaTransfrom);
                if (!isActor || !billZoomed.Add(fpc)) return false;
                var npc = BillNpcField.GetValue(__instance);
                var head = npc == null ? null : AccessTools.Method(npc.GetType(), "GetHeadTransform")?.Invoke(npc, null) as Transform;
                if (head != null) fpc.LookAtTargetContinuously(head, 2f, 1.5f, 2f, true, 40f);
                self?.Logger.LogInfo("Porch zoom for " + fpc.name + " (" + billZoomed.Count + " of 2).");
                if (billZoomed.Count == 1) {
                    BillLocalZoomField?.SetValue(__instance, true);
                    AudioManager.Instance?.PlayAudioWithKey("EvesdropTension2");
                    (BillBlockerField?.GetValue(__instance) as GameObject)?.SetActive(true);
                    if (BillProtectWaitMethod?.Invoke(__instance, null) is IEnumerator wait) __instance.StartCoroutine(wait);
                    BillZoomCountMethod?.Invoke(__instance, null);
                }
            } catch (Exception ex) { self?.WarnOnce("Porch zoom failed: " + (ex.InnerException ?? ex).Message); }
            return false;
        }

        static void BillZoomResetPostfix() { billZoomed.Clear(); }
    }
}
