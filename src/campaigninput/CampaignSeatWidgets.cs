using System;
using System.Reflection;
using HarmonyLib;
using UnityEngine;

namespace ScratchCreek.LocalCoop {
    // Stock progress widgets that sit in the middle of the full screen and belong to one survivor (the bath bar in
    // chapter 5). In split-screen they move to the middle of that seat's half, the same size and style.
    public sealed partial class CampaignInputBridge {
        static readonly FieldInfo BathSliderGoField = AccessTools.Field(typeof(GameplayManagerParsonage), "bathSliderGameObject");
        static RectTransform bathSliderRect; static Vector2 bathSliderHome; static int bathSliderLogged;

        void BindSeatWidgets(Harmony hooks, BindingFlags flags) {
            BindPottyAim(hooks, flags);
            var m = AccessTools.DeclaredMethod(typeof(GameplayManagerParsonage), "SetActiveBathSlider", new[] { typeof(bool) });
            if (m == null || BathSliderGoField == null) { gateNotes.Add("seat widgets: bath slider missing"); return; }
            hooks.Patch(m, postfix: new HarmonyMethod(typeof(CampaignInputBridge).GetMethod(nameof(BathSliderPostfix), flags)));
            var towel = AccessTools.DeclaredMethod(typeof(GameplayManagerParsonage), "SetActiveInventoryTowel", new[] { typeof(bool) });
            if (towel != null && TowelUiField != null)
                hooks.Patch(towel, postfix: new HarmonyMethod(typeof(CampaignInputBridge).GetMethod(nameof(TowelUiPostfix), flags)));
            else gateNotes.Add("seat widgets: towel inventory missing");
        }

        // The towel "inventory" tag sits at the top right of the full screen and is always Marcus's (he carries them).
        // In split-screen it goes to the top right of Marcus's half.
        static readonly FieldInfo TowelUiField = AccessTools.Field(typeof(GameplayManagerParsonage), "towelInventoryUI");
        static RectTransform towelUiRect; static Vector2 towelUiHome; static int towelUiLogged;

        static void TowelUiPostfix(GameplayManagerParsonage __instance, bool value) {
            try {
                var go = TowelUiField.GetValue(__instance) as GameObject;
                var rt = go == null ? null : go.transform as RectTransform;
                if (rt == null) return;
                if (!ReferenceEquals(towelUiRect, rt)) { towelUiRect = rt; towelUiHome = rt.anchoredPosition; }
                if (!value || !SplitView.Present) { rt.anchoredPosition = towelUiHome; return; }
                var canvas = rt.GetComponentInParent<Canvas>();
                float scale = canvas == null || canvas.scaleFactor <= 0.01f ? 1f : canvas.scaleFactor;
                float anchorX = (rt.anchorMin.x + rt.anchorMax.x) * 0.5f;
                bool marcusRight = secondaryRecord.survivor == Survivor.Marcus;
                // Keep its distance from the screen edge it hugs, measured inside Marcus's half.
                float half = Screen.width * 0.5f / scale;
                float dx = anchorX > 0.5f ? (marcusRight ? 0f : -half) : (marcusRight ? half : 0f);
                rt.anchoredPosition = new Vector2(towelUiHome.x + dx, towelUiHome.y);
                int side = marcusRight ? 1 : -1;
                if (towelUiLogged != side) { towelUiLogged = side; self?.Logger.LogInfo("Towel tag placed on Marcus's half (dx=" + dx.ToString("0") + ", anchor x=" + anchorX.ToString("0.00") + ")."); }
            } catch (Exception ex) { self?.WarnOnce("Towel tag placement failed: " + ex.Message); }
        }

        static void BathSliderPostfix(GameplayManagerParsonage __instance, bool value) {
            try {
                var go = BathSliderGoField.GetValue(__instance) as GameObject;
                var rt = go == null ? null : go.transform as RectTransform;
                if (rt == null) return;
                if (!ReferenceEquals(bathSliderRect, rt)) { bathSliderRect = rt; bathSliderHome = rt.anchoredPosition; }
                if (!value || !SplitView.Active) { rt.anchoredPosition = bathSliderHome; return; }
                var canvas = rt.GetComponentInParent<Canvas>();
                float scale = canvas == null || canvas.scaleFactor <= 0.01f ? 1f : canvas.scaleFactor;
                float quarter = Screen.width * 0.25f / scale;
                int side = InSecondaryScope ? 1 : -1;
                rt.anchoredPosition = new Vector2(bathSliderHome.x + side * quarter, bathSliderHome.y);
                if (bathSliderLogged != side) { bathSliderLogged = side; self?.Logger.LogInfo("Bath bar placed on the " + (side > 0 ? "second" : "first") + " seat half (dx=" + (side * quarter).ToString("0") + ")."); }
            } catch (Exception ex) { self?.WarnOnce("Bath bar placement failed: " + ex.Message); }
        }
    }
}
