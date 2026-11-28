using System;
using System.Collections.Generic;
using System.Reflection;
using System.Reflection.Emit;
using BepInEx.Logging;
using HarmonyLib;
using Unity.Netcode;
using UnityEngine;

namespace ScratchCreek.SecondaryRig {
    // In local split both actors are owned by this machine. PlayerVisual drives the *other* player's body only
    // on the non-owner path (if (!IsOwner) ... / if (IsOwner) return;), so the partner's model never walked,
    // crouched, sat down in seats, gripped held items or turned its head. For the two rig visuals, the pose code
    // now takes the remote path; the owner-only writes it skips (head rotation, focus) are done first here.
    static class RigVisualView {
        static readonly MethodInfo IsOwnerGetter = AccessTools.PropertyGetter(typeof(NetworkBehaviour), "IsOwner");
        static readonly MethodInfo OwnerView = AccessTools.Method(typeof(RigVisualView), nameof(ViewIsOwner));
        static readonly FieldInfo CameraRotationF = AccessTools.Field(typeof(PlayerVisual), "cameraRotation");
        static readonly FieldInfo FocusValueF = AccessTools.Field(typeof(PlayerVisual), "focusValue");
        static readonly FieldInfo CameraTF = AccessTools.Field(typeof(PlayerVisual), "cameraT");
        static readonly FieldInfo FpcF = AccessTools.Field(typeof(PlayerVisual), "firstPersonController");
        static readonly HashSet<int> sittingSynced = new HashSet<int>();

        static bool ViewIsOwner(NetworkBehaviour b) {
            var v = b as PlayerVisual;
            if (v != null && SecondaryRig.IsRigVisual(v)) return false;
            return b != null && b.IsOwner;
        }

        public static void Apply(Harmony h, ManualLogSource log) {
            if (IsOwnerGetter == null || OwnerView == null) throw new MissingMethodException("NetworkBehaviour.IsOwner");
            var t = typeof(PlayerVisual);
            var transpiler = new HarmonyMethod(AccessTools.Method(typeof(RigVisualView), nameof(SwapOwner)));
            int n = 0;
            foreach (var name in new[] { "OnPlayerStateChanged", "ItemPick_InteractableChanged", "OnPlayerSittingChanged", "LateUpdate", "SyncFocusValue" }) {
                var m = AccessTools.DeclaredMethod(t, name);
                if (m == null) { log.LogWarning("Partner pose view: PlayerVisual." + name + " missing"); continue; }
                h.Patch(m, transpiler: transpiler); n++;
            }
            foreach (var m in AccessTools.GetDeclaredMethods(t)) {
                if (m.Name != "SyncHeadBone") continue;
                h.Patch(m, prefix: new HarmonyMethod(AccessTools.Method(typeof(RigVisualView), nameof(BeforeHeadSync))), transpiler: transpiler); n++;
            }
            var focus = AccessTools.DeclaredMethod(t, "SyncFocusValue");
            if (focus != null) h.Patch(focus, prefix: new HarmonyMethod(AccessTools.Method(typeof(RigVisualView), nameof(BeforeFocusSync))));
            var rotate = AccessTools.DeclaredMethod(t, "RotateCharacter");
            // The owner's controller already turns the root; the remote turn-in-place would fight it.
            if (rotate != null) h.Patch(rotate, prefix: new HarmonyMethod(AccessTools.Method(typeof(RigVisualView), nameof(SkipRotate))));
            var late = AccessTools.DeclaredMethod(t, "LateUpdate");
            if (late != null) h.Patch(late, prefix: new HarmonyMethod(AccessTools.Method(typeof(RigVisualView), nameof(BeforeLate))));
            log.LogInfo("Partner pose view: " + n + " PlayerVisual methods take the remote path for rig actors.");
        }

        static IEnumerable<CodeInstruction> SwapOwner(IEnumerable<CodeInstruction> code) {
            foreach (var ci in code) {
                if ((ci.opcode == OpCodes.Call || ci.opcode == OpCodes.Callvirt) && ci.operand is MethodInfo mi && mi == IsOwnerGetter)
                    yield return new CodeInstruction(OpCodes.Call, OwnerView) { labels = ci.labels, blocks = ci.blocks };
                else yield return ci;
            }
        }

        static void BeforeHeadSync(PlayerVisual __instance) {
            if (!SecondaryRig.IsRigVisual(__instance) || CameraRotationF == null || CameraTF == null) return;
            var cam = CameraTF.GetValue(__instance) as Transform;
            var nv = CameraRotationF.GetValue(__instance) as NetworkVariable<Quaternion>;
            if (cam == null || nv == null) return;
            try { if (Quaternion.Angle(nv.Value, cam.rotation) > 0.05f) nv.Value = cam.rotation; } catch { }
        }

        static void BeforeFocusSync(PlayerVisual __instance) {
            if (!SecondaryRig.IsRigVisual(__instance) || FocusValueF == null || FpcF == null) return;
            var fpc = FpcF.GetValue(__instance) as FirstPersonController;
            var nv = FocusValueF.GetValue(__instance) as NetworkVariable<float>;
            if (fpc == null || nv == null) return;
            try { float f = fpc.GetFocusValue(); if (Mathf.Abs(nv.Value - f) > 0.001f) nv.Value = f; } catch { }
        }

        static bool SkipRotate(PlayerVisual __instance) => !SecondaryRig.IsRigVisual(__instance);

        // Sitting/standing that happened before the view took over (e.g. chapter starts in a seat) is replayed once.
        static void BeforeLate(PlayerVisual __instance) {
            if (!SecondaryRig.IsRigVisual(__instance)) { if (__instance != null) sittingSynced.Remove(__instance.GetInstanceID()); return; }
            int id = __instance.GetInstanceID();
            if (sittingSynced.Contains(id)) return;
            sittingSynced.Add(id);
            var fpc = FpcF == null ? null : FpcF.GetValue(__instance) as FirstPersonController;
            if (fpc == null) return;
            try {
                var sit = AccessTools.Method(typeof(PlayerVisual), "OnPlayerSittingChanged");
                var args = Activator.CreateInstance(typeof(FirstPersonController.OnSittingChangeEventArgs), new object[] { fpc.IsPlayerSitting() });
                sit?.Invoke(__instance, new object[] { fpc, args });
                var st = AccessTools.Method(typeof(PlayerVisual), "OnPlayerStateChanged");
                st?.Invoke(__instance, new object[] { fpc, new FirstPersonController.PlayerStateChangedEventArgs(fpc.CurrentState) });
            } catch { }
        }
    }
}
