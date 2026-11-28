using System;
using HarmonyLib;
using UnityEngine;
using UnityEngine.UI;

namespace ScratchCreek.LocalCoop {
    // Hiding noise meter (microphone level the hunters can hear). Stock has one bar for the one local player. In
    // split each hiding seat gets its own bar on its own half: the stock bar for the first seat, a visual copy for the
    // second seat that mirrors the stock bar's level and colour. The stock bar keeps running (hidden by alpha) while
    // anyone hides, so the stock "heard you" event works as long as one of the two is hiding.
    public sealed partial class CampaignInputBridge {
        static readonly bool[] voiceWants = new bool[2];
        static GameObject voiceClone;
        static CanvasGroup voiceStockGroup;
        static Slider voiceStockSlider, voiceCloneSlider;
        static Image voiceStockFill, voiceCloneFill;

        static void VoiceBarsPrefix(GameplayManager __instance, ref bool value) {
            var me = self;
            if (me == null || VoiceBarField == null) return;
            if (!SplitView.Active || SplitView.Suspended) { ResetVoiceBars(); return; }
            try {
                var bar = VoiceBarField.GetValue(__instance) as Component;
                if (bar == null) return;
                bool second = InSecondaryScope;
                if (second) voiceWants[1] = value;
                else {
                    voiceWants[0] = value;
                    // Story code (outside any seat) switching the meter off ends the hiding for both, unless the
                    // second seat is still sitting in its hiding spot.
                    if (!value && voiceWants[1]) {
                        var actor = SecondaryActor(__instance);
                        var fpc = actor == null ? null : actor.GetComponent<FirstPersonController>();
                        if (fpc == null || !fpc.IsPlayerSitting()) voiceWants[1] = false;
                    }
                }
                value = voiceWants[0] || voiceWants[1];
                var rt = bar.transform as RectTransform;
                me.PlaceOnHalf(rt, false, "noise meter");
                if (voiceStockGroup == null) voiceStockGroup = bar.GetComponent<CanvasGroup>() ?? bar.gameObject.AddComponent<CanvasGroup>();
                voiceStockGroup.alpha = voiceWants[0] ? 1f : 0f;
                if (voiceWants[1]) me.EnsureVoiceClone(bar, rt);
                if (voiceClone != null) voiceClone.SetActive(voiceWants[1]);
                self?.Logger.LogInfo("Noise meters: first seat " + (voiceWants[0] ? "on" : "off") + ", second seat " + (voiceWants[1] ? "on" : "off") + ".");
            } catch (Exception ex) { me.WarnOnce("Noise meter placement failed: " + ex.Message); }
        }

        void EnsureVoiceClone(Component bar, RectTransform rt) {
            if (voiceClone != null) return;
            bool was = bar.gameObject.activeSelf;
            bar.gameObject.SetActive(false); // the copy is born inactive: no Awake/Start of the stock script
            try {
                voiceClone = UnityEngine.Object.Instantiate(bar.gameObject, rt.parent, false);
            } finally { bar.gameObject.SetActive(was); }
            voiceClone.name = bar.gameObject.name + " (second seat)";
            var script = voiceClone.GetComponent<VoiceActivityBar>();
            if (script != null) UnityEngine.Object.DestroyImmediate(script);
            var cg = voiceClone.GetComponent<CanvasGroup>();
            if (cg != null) cg.alpha = 1f;
            var crt = voiceClone.transform as RectTransform;
            if (halfSpots.TryGetValue(rt.GetInstanceID(), out var spot) && crt != null) {
                crt.anchorMin = spot.AMin; crt.anchorMax = spot.AMax; crt.localScale = spot.Scale;
            }
            PlaceOnHalf(crt, true, "noise meter copy");
            voiceStockSlider = bar.GetComponent<Slider>();
            voiceCloneSlider = voiceClone.GetComponent<Slider>();
            voiceStockFill = voiceStockSlider != null && voiceStockSlider.fillRect != null ? voiceStockSlider.fillRect.GetComponent<Image>() : null;
            voiceCloneFill = voiceCloneSlider != null && voiceCloneSlider.fillRect != null ? voiceCloneSlider.fillRect.GetComponent<Image>() : null;
        }

        void UpdateVoiceBars() {
            if (voiceClone == null && voiceStockGroup == null) return;
            if (!SplitView.Active || SplitView.Suspended) { ResetVoiceBars(); return; }
            if (voiceClone == null || !voiceClone.activeSelf) return;
            if (voiceStockSlider != null && voiceCloneSlider != null) voiceCloneSlider.value = voiceStockSlider.value;
            if (voiceStockFill != null && voiceCloneFill != null) voiceCloneFill.color = voiceStockFill.color;
        }

        static void ResetVoiceBars() {
            voiceWants[0] = voiceWants[1] = false;
            if (voiceStockGroup != null) voiceStockGroup.alpha = 1f;
            voiceStockGroup = null;
            if (voiceClone != null) UnityEngine.Object.Destroy(voiceClone);
            voiceClone = null;
            voiceStockSlider = voiceCloneSlider = null;
            voiceStockFill = voiceCloneFill = null;
        }
    }
}
