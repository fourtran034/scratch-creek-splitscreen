using System;
using System.Reflection;
using HarmonyLib;
using UnityEngine;

namespace ScratchCreek.LocalCoop {
    // MultiGrabItem.FixedUpdate feeds both grip targets from FirstPersonController.localPlayer. Both seats share one
    // client id, so when Marcus and Tessa carry together (fallen tree, couch) both grips followed the same actor and the
    // item was dragged by one player only. Each grip's target is recomputed from the actor that holds that side.
    public sealed partial class CampaignInputBridge {
        static MultiGrabItem fixedGripItem;
        static readonly float[] nextGripLog = new float[2];

        void BindDuoCarry(Harmony hooks, BindingFlags flags) {
            var fixedUpdate = AccessTools.DeclaredMethod(typeof(MultiGrabItem), "FixedUpdate", Type.EmptyTypes);
            var updateGrip = AccessTools.DeclaredMethod(typeof(MultiGrabItem), "UpdateGripServerRpc");
            if (fixedUpdate == null || updateGrip == null) { gateNotes.Add("duo carry: MultiGrabItem.FixedUpdate/UpdateGripServerRpc missing"); return; }
            hooks.Patch(fixedUpdate,
                prefix: new HarmonyMethod(typeof(CampaignInputBridge).GetMethod(nameof(GripFixedPrefix), flags)),
                finalizer: new HarmonyMethod(typeof(CampaignInputBridge).GetMethod(nameof(GripFixedFinalizer), flags)));
            hooks.Patch(updateGrip, prefix: new HarmonyMethod(typeof(CampaignInputBridge).GetMethod(nameof(UpdateGripPrefix), flags)));
        }

        static void GripFixedPrefix(MultiGrabItem __instance) { fixedGripItem = __instance; }
        static Exception GripFixedFinalizer(Exception __exception) { fixedGripItem = null; return __exception; }

        static void UpdateGripPrefix(MultiGrabItem __instance, bool gripRight, ref Vector3 gripPosition) {
            if (!SplitView.Present || __instance == null || !ReferenceEquals(fixedGripItem, __instance)) return;
            try {
                var actor = ActorForSide(__instance, gripRight);
                if (actor == null || actor.playerCamera == null) return;
                var right = __instance.transform.right;
                var look = Vector3.Dot(actor.playerCamera.transform.forward, right) * right;
                gripPosition = actor.transform.position + look;
                int slot = gripRight ? 0 : 1;
                if (Time.unscaledTime >= nextGripLog[slot]) {
                    nextGripLog[slot] = Time.unscaledTime + 1.5f;
                    var grip = __instance.GetGripPosition(gripRight);
                    self?.Logger.LogInfo("Duo carry " + (gripRight ? "R" : "L") + " actor=" + actor.name + " target=" + gripPosition.ToString("0.0") +
                        " grip=" + grip.ToString("0.0") + " duo=" + __instance.duoHold + ".");
                }
            } catch (Exception ex) { self?.WarnOnce("Duo carry grip: " + ex.Message); }
        }
    }
}
