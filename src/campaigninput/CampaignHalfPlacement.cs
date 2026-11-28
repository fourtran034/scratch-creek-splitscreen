using System;
using System.Collections.Generic;
using System.Reflection;
using HarmonyLib;
using UnityEngine;

namespace ScratchCreek.LocalCoop {
    // One-line thoughts ("the door is locked", hints) and the hiding noise meter are personal: the stock draws them
    // for the one local player, centred / at the right screen edge. In split they go to the half of the seat they
    // belong to (the seat whose action or scope raised them), at the same relative spot inside that half.
    public sealed partial class CampaignInputBridge {
        sealed class HalfSpot { public RectTransform Rt; public Vector2 AMin, AMax; public Vector3 Scale; public bool Placed; }
        readonly Dictionary<int, HalfSpot> halfSpots = new Dictionary<int, HalfSpot>();
        bool halfWarned;
        static float thoughtSecondUntil = -1f;
        static readonly FieldInfo SubShadowField = AccessTools.Field(typeof(SubManager), "subShadow");
        static readonly FieldInfo VoiceBarField = AccessTools.Field(typeof(GameplayManager), "voiceActivityBar");

        void BindHalfPlacements(Harmony hooks, BindingFlags flags) {
            int n = 0;
            foreach (var m in typeof(SubManager).GetMethods(BindingFlags.Instance | BindingFlags.Public | BindingFlags.DeclaredOnly)) {
                if (m.Name == "ShowSub") { hooks.Patch(m, prefix: new HarmonyMethod(typeof(CampaignInputBridge).GetMethod(nameof(ThoughtShowPrefix), flags))); n++; }
                else if (m.Name == "ShowAndHideSub") { hooks.Patch(m, prefix: new HarmonyMethod(typeof(CampaignInputBridge).GetMethod(nameof(ThoughtRequestPrefix), flags))); n++; }
            }
            var bar = AccessTools.DeclaredMethod(typeof(GameplayManager), "SetActiveVoiceActivityBar", new[] { typeof(bool) });
            if (bar != null) { hooks.Patch(bar, prefix: new HarmonyMethod(typeof(CampaignInputBridge).GetMethod(nameof(VoiceBarsPrefix), flags))); n++; }
            else gateNotes.Add("half placement: SetActiveVoiceActivityBar missing");
            Logger.LogInfo("Half placement ready (" + n + " hooks): thoughts and noise meter on their seat's half.");
        }

        static void ThoughtRequestPrefix(object[] __args) {
            if (!SplitView.Present) return;
            if (InSecondaryScope) {
                float wait = 0f;
                if (__args != null && __args.Length >= 3 && __args[2] is float w) wait = w;
                thoughtSecondUntil = Time.unscaledTime + wait + 0.5f;
            } else thoughtSecondUntil = -1f;
        }

        static void ThoughtShowPrefix(SubManager __instance) {
            var me = self;
            if (me == null || !SplitView.Active || SplitView.Suspended || SubShadowField == null) return;
            try {
                var shadow = SubShadowField.GetValue(__instance) as GameObject;
                if (shadow == null) return;
                bool second = InSecondaryScope || Time.unscaledTime < thoughtSecondUntil;
                me.PlaceOnHalf(TopUnderCanvas(shadow.transform), second, "thought");
            } catch (Exception ex) { me.WarnOnce("Thought placement failed: " + ex.Message); }
        }

        // The child of the root canvas that holds t (anchors of that one are relative to the whole screen).
        static RectTransform TopUnderCanvas(Transform t) {
            var canvas = t.GetComponentInParent<Canvas>();
            if (canvas == null) return t as RectTransform;
            var root = canvas.rootCanvas.transform;
            while (t.parent != null && t.parent != root) t = t.parent;
            return t as RectTransform;
        }

        void PlaceOnHalf(RectTransform rt, bool second, string what) {
            if (rt == null) return;
            var parent = rt.parent as RectTransform;
            var canvas = rt.GetComponentInParent<Canvas>();
            if (parent == null || canvas == null) return;
            var rootRect = canvas.rootCanvas.transform as RectTransform;
            float fullW = rootRect != null ? rootRect.rect.width : parent.rect.width;
            if (parent.rect.width < fullW * 0.9f) return; // not a full-screen parent: anchors would not mean halves
            int id = rt.GetInstanceID();
            if (!halfSpots.TryGetValue(id, out var spot) || spot.Rt == null) {
                spot = new HalfSpot { Rt = rt, AMin = rt.anchorMin, AMax = rt.anchorMax, Scale = rt.localScale };
                halfSpots[id] = spot;
            }
            float off = second ? 0.5f : 0f;
            rt.anchorMin = new Vector2(spot.AMin.x * 0.5f + off, spot.AMin.y);
            rt.anchorMax = new Vector2(spot.AMax.x * 0.5f + off, spot.AMax.y);
            // Keep it inside its half: a box wider than the half shrinks (only as much as needed).
            rt.localScale = spot.Scale;
            float w = rt.rect.width * Mathf.Abs(spot.Scale.x);
            float half = parent.rect.width * 0.5f;
            if (w > half * 0.94f && w > 1f) rt.localScale = spot.Scale * (half * 0.94f / w);
            if (!spot.Placed) Logger.LogInfo("Half placement: " + what + " on the " + (second ? "second" : "first") + " seat half.");
            spot.Placed = true;
        }

        void UpdateHalfPlacements() {
            if (halfSpots.Count == 0) return;
            bool want = SplitView.Active && !SplitView.Suspended;
            if (want) return;
            List<int> dead = null;
            foreach (var kv in halfSpots) {
                var s = kv.Value;
                if (s.Rt == null) { (dead ?? (dead = new List<int>())).Add(kv.Key); continue; }
                if (!s.Placed) continue;
                s.Rt.anchorMin = s.AMin; s.Rt.anchorMax = s.AMax; s.Rt.localScale = s.Scale; s.Placed = false;
            }
            if (dead != null) foreach (var k in dead) halfSpots.Remove(k);
        }
    }
}
