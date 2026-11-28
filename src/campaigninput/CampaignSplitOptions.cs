using System;
using System.Collections.Generic;
using System.Reflection;
using System.Reflection.Emit;
using HarmonyLib;
using UnityEngine;

namespace ScratchCreek.LocalCoop {
    // Floating dialogue choices (OptionsCanvasManager, chapters 4+). Stock floats the choices next to the NPC with a
    // full-screen helper camera (a child of Camera.main), and picks the choice under the *screen centre* - which in a
    // split is the seam between the halves. Result: choices clipped off the right edge and impossible to aim at.
    // Here the choices belong to one seat at a time (the "owner"): the helper camera takes that seat's viewport and
    // pose, the centre ray is that seat's crosshair, the distance/facing checks use that seat's camera, and only that
    // seat's interact button picks a choice. Owner: Marcus-only/Tessa-only NPC flags first, otherwise the seat that is
    // looking at the NPC (both looking: whoever clicked the NPC). Kept for the whole conversation.
    public sealed partial class CampaignInputBridge {
        static readonly FieldInfo OptHelperField = AccessTools.Field(typeof(OptionsCanvasManager), "currentFloationgOptionHelper");
        static readonly FieldInfo OptVhsField = AccessTools.Field(typeof(OptionsCanvasManager), "vhsCamera");
        static readonly FieldInfo OptRenderedField = AccessTools.Field(typeof(OptionsCanvasManager), "optionRendered");
        static readonly FieldInfo OptMaxDistanceField = AccessTools.Field(typeof(OptionsCanvasManager), "maxDistance");
        static readonly MethodInfo OptOnInteractMethod = AccessTools.Method(typeof(OptionsCanvasManager), "Instance_OnInteract");
        static OptionsCanvasManager liveOptions;
        static FloatingOptionsHelper ownerHelper;
        static bool ownerSecondary, optionsVhsHomeKnown;
        static Rect optionsVhsHomeRect; static Vector3 optionsVhsHomePos; static Quaternion optionsVhsHomeRot;

        void BindSplitOptions(Harmony hooks, BindingFlags flags) {
            var t = typeof(OptionsCanvasManager);
            if (OptHelperField == null || OptVhsField == null) { gateNotes.Add("split options: OptionsCanvasManager fields missing"); return; }
            var transpiler = new HarmonyMethod(typeof(CampaignInputBridge).GetMethod(nameof(OptionsTranspiler), flags));
            int patched = 0;
            foreach (var name in new[] { "LateUpdate", "OnInteractWithDialogue", "IsInOptionDistance", "OnOptionRender", "HandleScrollWheelNavigation" }) {
                var m = AccessTools.DeclaredMethod(t, name);
                if (m == null) continue;
                hooks.Patch(m, transpiler: transpiler); patched++;
            }
            hooks.Patch(AccessTools.DeclaredMethod(t, "LateUpdate"), prefix: new HarmonyMethod(typeof(CampaignInputBridge).GetMethod(nameof(OptionsLateUpdatePrefix), flags)));
            hooks.Patch(AccessTools.DeclaredMethod(t, "LateUpdate"), postfix: new HarmonyMethod(typeof(CampaignInputBridge).GetMethod(nameof(OptionsLateUpdatePostfix), flags)));
            var should = AccessTools.DeclaredMethod(t, "ShouldRenderOptions");
            if (should != null) hooks.Patch(should, prefix: new HarmonyMethod(typeof(CampaignInputBridge).GetMethod(nameof(OptionsShouldRenderPrefix), flags)));
            foreach (var name in new[] { "Instance_OnInteract", "Instance_OnDialogueInteract" }) {
                var m = AccessTools.DeclaredMethod(t, name);
                if (m != null) hooks.Patch(m, prefix: new HarmonyMethod(typeof(CampaignInputBridge).GetMethod(nameof(OptionsNativeInputPrefix), flags)));
            }
            var open = AccessTools.DeclaredMethod(t, "OnResponcePanelOpen");
            if (open != null) hooks.Patch(open, prefix: new HarmonyMethod(typeof(CampaignInputBridge).GetMethod(nameof(OptionsPanelOpenPrefix), flags)));
            if (patched < 3) gateNotes.Add("split options: only " + patched + " methods transpiled");
        }

        static IEnumerable<CodeInstruction> OptionsTranspiler(IEnumerable<CodeInstruction> instructions) {
            var camMain = AccessTools.PropertyGetter(typeof(Camera), "main");
            var screenWidth = AccessTools.PropertyGetter(typeof(Screen), "width");
            var ownCam = AccessTools.Method(typeof(CampaignInputBridge), nameof(OptionsCamera));
            var ownWidth = AccessTools.Method(typeof(CampaignInputBridge), nameof(OptionsCentreWidth));
            foreach (var ins in instructions) {
                MethodInfo swap = ins.Calls(camMain) ? ownCam : ins.Calls(screenWidth) ? ownWidth : null;
                if (swap == null) { yield return ins; continue; }
                var call = new CodeInstruction(OpCodes.Call, swap);
                call.labels.AddRange(ins.labels); call.blocks.AddRange(ins.blocks);
                yield return call;
            }
        }

        static Camera SecondSeatCamera() {
            var actor = SecondaryActor(GameplayManager.Instance);
            var fpc = actor == null ? null : actor.GetComponent<FirstPersonController>();
            return fpc == null ? null : fpc.playerCamera;
        }

        static Camera NativeSeatCamera() {
            var gm = GameplayManager.Instance;
            var actor = ActorOf(gm, OppositeSurvivor(secondaryRecord.survivor));
            var fpc = actor == null ? null : actor.GetComponent<FirstPersonController>();
            return fpc != null && fpc.playerCamera != null ? fpc.playerCamera : Camera.main;
        }

        static bool Sees(Camera cam, Transform target, float maxDistance) {
            if (cam == null || target == null) return false;
            var d = target.position - cam.transform.position;
            return d.magnitude <= maxDistance && Vector3.Dot(cam.transform.forward, d.normalized) > 0.35f;
        }

        // Decides (once per floating-options helper) which seat owns the choices.
        static bool OptionsOwnerIsSecondary() {
            if (!SplitView.Active) { ownerHelper = null; ownerSecondary = false; return false; }
            var m = liveOptions != null ? liveOptions : (liveOptions = UnityEngine.Object.FindObjectOfType<OptionsCanvasManager>());
            var helper = m == null ? null : OptHelperField.GetValue(m) as FloatingOptionsHelper;
            if (helper == null) { ownerHelper = null; ownerSecondary = false; return false; }
            if (ReferenceEquals(helper, ownerHelper)) return ownerSecondary;
            bool second = false; string why = "default first seat";
            try {
                var npc = helper.GetNpc();
                bool mOnly = npc != null && npc.GetVarNPCBase(NPCBaseVarNames.MarcusOnly);
                bool tOnly = npc != null && npc.GetVarNPCBase(NPCBaseVarNames.TessaOnly);
                if (mOnly != tOnly) { second = (mOnly ? Survivor.Marcus : Survivor.Tessa) == secondaryRecord.survivor; why = mOnly ? "Marcus-only" : "Tessa-only"; }
                else {
                    float max = OptMaxDistanceField == null ? 10f : (float)OptMaxDistanceField.GetValue(m);
                    var bone = helper.GetUIRigBone();
                    bool nativeSees = Sees(NativeSeatCamera(), bone, max), secondSees = Sees(SecondSeatCamera(), bone, max);
                    if (secondSees && !nativeSees) { second = true; why = "only the second seat faces it"; }
                    else if (secondSees && nativeSees && npc != null) {
                        var clicker = npc.GetVarNPCBase(NPCBaseVarNames.IsClickedByMarcus) ? Survivor.Marcus : Survivor.Tessa;
                        second = clicker == secondaryRecord.survivor; why = "both face it, clicked by " + clicker;
                    } else why = nativeSees ? "only the first seat faces it" : "nobody faces it yet";
                }
            } catch (Exception ex) { self?.WarnOnce("Split options owner failed: " + ex.Message); }
            ownerHelper = helper; ownerSecondary = second;
            self?.Logger.LogInfo("Dialogue choices belong to the " + (second ? "second seat (" + secondaryRecord.survivor + ")" : "first seat") + ": " + why + ".");
            return second;
        }

        // Replaces Camera.main inside OptionsCanvasManager.
        static Camera OptionsCamera() {
            if (!SplitView.Active) return Camera.main;
            if (OptionsOwnerIsSecondary()) { var c = SecondSeatCamera(); if (c != null) return c; }
            return NativeSeatCamera();
        }

        // Replaces Screen.width inside OptionsCanvasManager: stock aims at (width/2, height/2); answer twice the
        // owner's viewport centre so that point is the owner's crosshair.
        static int OptionsCentreWidth() {
            if (!SplitView.Active) return Screen.width;
            var cam = OptionsCamera();
            if (cam == null) return Screen.width;
            var r = cam.pixelRect;
            return Mathf.RoundToInt(2f * (r.x + r.width * 0.5f));
        }

        static void OptionsLateUpdatePrefix(OptionsCanvasManager __instance) {
            liveOptions = __instance;
            var vhs = OptVhsField.GetValue(__instance) as Camera;
            if (vhs == null) return;
            if (!optionsVhsHomeKnown) { optionsVhsHomeKnown = true; optionsVhsHomeRect = vhs.rect; optionsVhsHomePos = vhs.transform.localPosition; optionsVhsHomeRot = vhs.transform.localRotation; }
            if (!SplitView.Active) {
                if (vhs.rect != optionsVhsHomeRect) { vhs.rect = optionsVhsHomeRect; vhs.transform.localPosition = optionsVhsHomePos; vhs.transform.localRotation = optionsVhsHomeRot; }
                return;
            }
            var cam = OptionsCamera();
            if (cam == null) return;
            vhs.rect = cam.rect;
            vhs.fieldOfView = cam.fieldOfView;
            if (ownerSecondary && cam != Camera.main) vhs.transform.SetPositionAndRotation(cam.transform.position, cam.transform.rotation);
            else { vhs.transform.localPosition = optionsVhsHomePos; vhs.transform.localRotation = optionsVhsHomeRot; }
        }

        static void OptionsPanelOpenPrefix(OptionsCanvasManager __instance) {
            liveOptions = __instance;
            ownerHelper = null; // re-decide for this set of choices
            OptionsLateUpdatePrefix(__instance);
        }

        // Marcus-only / Tessa-only checks are made for the owner, not the native seat.
        static bool OptionsShouldRenderPrefix(OptionsCanvasManager __instance, MethodBase __originalMethod, ref bool __result) {
            if (!SplitView.Active || InSecondaryScope) return true;
            liveOptions = __instance;
            if (!OptionsOwnerIsSecondary()) return true;
            EnterSecondaryScope();
            try { __result = (bool)__originalMethod.Invoke(__instance, null); }
            catch (Exception ex) { self?.WarnOnce("Split options render check failed: " + ex.Message); return true; }
            finally { ExitSecondaryScope(); }
            return false;
        }

        // The first seat's buttons do not pick the second seat's choices.
        static bool OptionsNativeInputPrefix() {
            if (!SplitView.Active || InSecondaryScope) return true;
            return !OptionsOwnerIsSecondary();
        }

        // Called from the second seat's interact button: if it owns visible choices, that press picks one.
        internal static bool TrySecondSeatOptionClick() {
            if (!SplitView.Active || OptOnInteractMethod == null) return false;
            var m = liveOptions;
            if (m == null || OptRenderedField == null || !(bool)OptRenderedField.GetValue(m)) return false;
            if (!OptionsOwnerIsSecondary()) return false;
            EnterSecondaryScope();
            try { OptOnInteractMethod.Invoke(m, null); }
            catch (Exception ex) { self?.WarnOnce("Second-seat choice failed: " + ex.Message); }
            finally { ExitSecondaryScope(); }
            self?.Logger.LogInfo("Second seat picked a dialogue choice.");
            return true;
        }

        // Stock floats the choices to the right of the NPC with room to spare on a full-width screen. A half is only
        // 960 px wide, so the list ran past the seam whenever the owner looked at the NPC. Keep the visible choices
        // inside the owner's half (small margin), the way they sit on a full screen; aiming still picks them as stock.
        static readonly FieldInfo OptRectField = AccessTools.Field(typeof(OptionsCanvasManager), "rectTransform");
        static readonly FieldInfo OptCanvasField = AccessTools.Field(typeof(OptionsCanvasManager), "canvas");
        static readonly Vector3[] optCorners = new Vector3[4];

        static void OptionsLateUpdatePostfix(OptionsCanvasManager __instance) {
            try {
                if (!SplitView.Active || OptRectField == null || OptCanvasField == null) return;
                var rt = OptRectField.GetValue(__instance) as RectTransform;
                var canvas = OptCanvasField.GetValue(__instance) as Canvas;
                if (rt == null || canvas == null || !rt.gameObject.activeInHierarchy) return;
                var cam = OptionsCamera();
                if (cam == null) return;
                var view = cam.pixelRect;
                Camera uiCam = canvas.renderMode == RenderMode.ScreenSpaceOverlay ? null : canvas.worldCamera;
                float minX = float.MaxValue, maxX = float.MinValue;
                foreach (var g in rt.GetComponentsInChildren<UnityEngine.UI.Graphic>(false)) {
                    if (g == null || !g.enabled) continue;
                    g.rectTransform.GetWorldCorners(optCorners);
                    for (int i = 0; i < 4; i++) {
                        var sp = RectTransformUtility.WorldToScreenPoint(uiCam, optCorners[i]);
                        if (sp.x < minX) minX = sp.x;
                        if (sp.x > maxX) maxX = sp.x;
                    }
                }
                if (minX == float.MaxValue) return;
                float margin = view.width * 0.04f, dx = 0f;
                if (maxX > view.xMax - margin) dx = view.xMax - margin - maxX;
                if (minX + dx < view.xMin + margin) dx = view.xMin + margin - minX;
                if (Mathf.Abs(dx) < 0.5f) return;
                var anchorScreen = RectTransformUtility.WorldToScreenPoint(uiCam, rt.position) + new Vector2(dx, 0f);
                if (uiCam == null) { rt.position += new Vector3(dx, 0f, 0f); return; }
                if (RectTransformUtility.ScreenPointToWorldPointInRectangle(canvas.transform as RectTransform, anchorScreen, uiCam, out var wp))
                    rt.position = wp;
            } catch (Exception ex) { self?.WarnOnce("Split options clamp failed: " + ex.Message); }
        }
    }
}
