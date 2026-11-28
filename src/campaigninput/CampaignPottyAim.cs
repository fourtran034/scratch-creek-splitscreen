using System;
using System.Collections.Generic;
using System.Reflection;
using System.Reflection.Emit;
using HarmonyLib;
using UnityEngine;

namespace ScratchCreek.LocalCoop {
    // Toilet scene (chapter 5). (1) Marcus's aiming (PeeControl.Update) reads the legacy "Mouse X/Y" axes, i.e. the
    // machine's mouse - the other seat's mouse when Marcus plays on the pad. In split-screen it reads Marcus's own
    // device: the pad's right stick, or the mouse when he is the keyboard seat. (2) The progress bar (PottyUI) sits
    // in the middle of the full screen; it moves to the middle of the half of the survivor in the toilet.
    public sealed partial class CampaignInputBridge {
        static readonly FieldInfo PottySliderField = AccessTools.Field(typeof(PottyUI), "slider");
        static readonly FieldInfo PottyPlayersField = AccessTools.Field(typeof(PottyHandler), "playersInsidePottyArea");
        static readonly FieldInfo PottyInUseField = AccessTools.Field(typeof(PottyHandler), "isInUse");
        static RectTransform pottySliderRect; static Vector2 pottySliderHome; static int pottySliderLogged, peeAimLogged;

        void BindPottyAim(Harmony hooks, BindingFlags flags) {
            var update = AccessTools.DeclaredMethod(typeof(PeeControl), "Update", Type.EmptyTypes);
            if (update != null && LegacyGetAxis != null)
                hooks.Patch(update, transpiler: new HarmonyMethod(typeof(CampaignInputBridge).GetMethod(nameof(PeeAimTranspiler), flags)));
            else gateNotes.Add("potty: PeeControl.Update missing");
            var show = AccessTools.DeclaredMethod(typeof(PottyUI), "ShowSlider", Type.EmptyTypes);
            var hide = AccessTools.DeclaredMethod(typeof(PottyUI), "HideSlider", Type.EmptyTypes);
            if (show != null && hide != null && PottySliderField != null) {
                hooks.Patch(show, postfix: new HarmonyMethod(typeof(CampaignInputBridge).GetMethod(nameof(PottyShowPostfix), flags)));
                hooks.Patch(hide, postfix: new HarmonyMethod(typeof(CampaignInputBridge).GetMethod(nameof(PottyHidePostfix), flags)));
            } else gateNotes.Add("potty: PottyUI slider missing");
        }

        static IEnumerable<CodeInstruction> PeeAimTranspiler(IEnumerable<CodeInstruction> instructions) {
            var axis = AccessTools.Method(typeof(CampaignInputBridge), nameof(PeeAimAxis));
            foreach (var ins in instructions) {
                if (ins.Calls(LegacyGetAxis)) ins.operand = axis;
                yield return ins;
            }
        }

        // Stock: delta = axis * 50 * dt degrees. A full stick gives about 60 degrees a second.
        static float PeeAimAxis(string name) {
            if (!SplitInputActive() || self == null || self.activeGamepadSeat != CampaignSeat.Marcus) return Input.GetAxis(name);
            var gp = self.SelectedPad();
            if (gp == null) return 0f;
            var stick = gp.rightStick.ReadValue();
            float v = name == "Mouse X" ? stick.x : name == "Mouse Y" ? stick.y : 0f;
            if (peeAimLogged == 0) { peeAimLogged = 1; self.Logger.LogInfo("Toilet aim reads Marcus's pad stick."); }
            return Mathf.Abs(v) > 0.12f ? v * 1.2f : 0f;
        }

        static void PottyShowPostfix(PottyUI __instance) {
            try {
                var go = PottySliderField.GetValue(__instance) as GameObject;
                var rt = go == null ? null : go.transform as RectTransform;
                if (rt == null) return;
                if (!ReferenceEquals(pottySliderRect, rt)) { pottySliderRect = rt; pottySliderHome = rt.anchoredPosition; }
                rt.anchoredPosition = pottySliderHome;
                if (!SplitView.Active) return;
                var gm = GameplayManager.Instance;
                var second = gm == null ? null : SecondaryActor(gm);
                FirstPersonController who = null;
                if (PottyPlayersField != null)
                    foreach (var ph in UnityEngine.Object.FindObjectsByType<PottyHandler>(FindObjectsSortMode.None)) {
                        var list = PottyPlayersField.GetValue(ph) as List<FirstPersonController>;
                        if (list == null || list.Count != 1 || list[0] == null) continue;
                        bool inUse = false;
                        try { inUse = PottyInUseField?.GetValue(ph) is Unity.Netcode.NetworkVariable<bool> nv && nv.Value; } catch { }
                        if (who == null || inUse) who = list[0];
                        if (inUse) break;
                    }
                bool right = who != null ? (second != null && ReferenceEquals(who.transform, second)) : InSecondaryScope;
                var canvas = rt.GetComponentInParent<Canvas>();
                float scale = canvas == null || canvas.scaleFactor <= 0.01f ? 1f : canvas.scaleFactor;
                float quarter = Screen.width * 0.25f / scale;
                int side = right ? 1 : -1;
                rt.anchoredPosition = new Vector2(pottySliderHome.x + side * quarter, pottySliderHome.y);
                if (pottySliderLogged != side) { pottySliderLogged = side; self?.Logger.LogInfo("Toilet bar placed on the " + (right ? "second" : "first") + " seat half (" + (who == null ? "scope" : who.name) + ", dx=" + (side * quarter).ToString("0") + ")."); }
            } catch (Exception ex) { self?.WarnOnce("Toilet bar placement failed: " + ex.Message); }
        }

        static void PottyHidePostfix(PottyUI __instance) {
            try {
                var go = PottySliderField.GetValue(__instance) as GameObject;
                var rt = go == null ? null : go.transform as RectTransform;
                if (rt != null && ReferenceEquals(pottySliderRect, rt)) rt.anchoredPosition = pottySliderHome;
            } catch { }
        }
    }
}
