using System;
using System.Collections.Generic;
using TMPro;
using Unity.Netcode;
using UnityEngine;
using UnityEngine.UI;

namespace ScratchCreek.LocalCoop {
    // Subtitles: the stock subtitle box sits at the bottom centre of the window, i.e. on the seam between the two
    // halves. During split the original box is centred under the left half and a display-only copy (same font,
    // box and typewriter progress, mirrored every frame) under the right half, so both players read every line
    // on their own screen. Full-screen moments (menus, cutscenes) get the stock single box back.
    public sealed partial class CampaignInputBridge {
        RectTransform subHolder, subCopy;
        Vector2 subHolderPos;
        bool subShifted, subWarned;
        float subLift;
        bool subLiftLogged;
        RectTransform subTalk, subTalkSecond;
        Transform subPtt;
        bool subPttHidden;
        static readonly System.Reflection.FieldInfo talkTextField = HarmonyLib.AccessTools.Field(typeof(UIManager), "talkText");
        readonly List<KeyValuePair<Transform, Transform>> subPairs = new List<KeyValuePair<Transform, Transform>>();

        void LateUpdate() {
            SafeUpdateSplitDivider();
            try { UpdateSplitAudioMix(); } catch (Exception ex) { WarnOnce("Split audio mix failed: " + ex.Message); }
            try { UpdateVoiceBars(); } catch (Exception ex) { WarnOnce("Noise meters failed: " + ex.Message); }
            try { UpdateHeardSkip(); } catch (Exception ex) { WarnOnce("Heard-line skip failed: " + ex.Message); }
            try { UpdateHalfPlacements(); } catch (Exception ex) { if (!halfWarned) { halfWarned = true; Logger.LogWarning("Half placement failed: " + ex.Message); } }
            try { UpdateSplitSubtitles(); }
            catch (Exception ex) { if (!subWarned) { subWarned = true; Logger.LogWarning("Split subtitles disabled: " + ex.Message); } RestoreSubtitles(); }
        }

        void UpdateSplitSubtitles() {
            if (subWarned) return;
            bool want = SplitView.Active && !SplitView.Suspended;
            if (subHolder == null) {
                if (!want) { HidePushToTalk(LocalTwoSeatUi()); return; }
                var ui = UIManager.Instance;
                if (ui == null) return;
                var t = ui.transform.Find("UI VHS/Dialogues Holder") as RectTransform;
                if (t == null) return;
                subHolder = t; subHolderPos = t.anchoredPosition; subShifted = false;
                if (subCopy != null) Destroy(subCopy.gameObject);
                subCopy = null; subPairs.Clear();
                subTalk = null; subTalkSecond = null; subPtt = null; subPttHidden = false; subLift = 0f;
            }
            if (!want) { RestoreSubtitles(); return; }
            var parent = subHolder.parent as RectTransform;
            float quarter = parent != null && parent.rect.width > 10f ? parent.rect.width / 4f : 480f;
            if (subCopy == null) BuildSubtitleCopy();
            float lift = Mathf.MoveTowards(subLift, SubtitleLiftTarget(parent), 900f * Time.unscaledDeltaTime);
            subLift = lift;
            subHolder.anchoredPosition = new Vector2(subHolderPos.x - quarter, subHolderPos.y + lift);
            subCopy.anchoredPosition = new Vector2(subHolderPos.x + quarter, subHolderPos.y + lift);
            if (!subShifted) { subShifted = true; Logger.LogInfo("Split subtitles: one box under each half."); }
            // The stock hides the dialogue box while a one-line thought is up: the copy follows.
            if (subCopy.gameObject.activeSelf != subHolder.gameObject.activeSelf) subCopy.gameObject.SetActive(subHolder.gameObject.activeSelf);
            HidePushToTalk(true);
            MirrorSubtitles();
        }

        // The stock "talk to partner" hint sits in the bottom-left corner; with the subtitle box centred under the
        // left half the two would overlap, so both boxes rise just above the hint while it is shown.
        readonly Vector3[] subCorners = new Vector3[4];
        float SubtitleLiftTarget(RectTransform parent) {
            if (parent == null) return 0f;
            var ui = UIManager.Instance;
            if (ui == null) return 0f;
            if (subTalk == null) {
                var go = talkTextField != null ? talkTextField.GetValue(ui) as GameObject : null;
                if (go != null) subTalk = go.GetComponent<RectTransform>();
            }
            if (subTalkSecond == null) subTalkSecond = ui.transform.Find("UI Noise/Talk Text (Tessa)") as RectTransform;
            float a = LiftFor(subTalk, parent), b = LiftFor(subTalkSecond, parent);
            float need = Mathf.Max(a, b);
            if (need > 0f && !subLiftLogged) { subLiftLogged = true; Logger.LogInfo("Split subtitles: boxes rise " + need.ToString("F0") + " above the talk prompt."); }
            return need > 0f ? Mathf.Min(need, 220f) : 0f;
        }

        float LiftFor(RectTransform hint, RectTransform parent) {
            if (hint == null || !hint.gameObject.activeInHierarchy) return 0f;
            // The hint and the subtitles live on different canvases: compare in screen pixels.
            hint.GetWorldCorners(subCorners);
            float talkTopPx = ScreenY(subCorners[1], hint);
            subHolder.GetWorldCorners(subCorners);
            Vector3 bottomWorld = subCorners[0];
            float boxBottomPx = ScreenY(bottomWorld, subHolder);
            Vector3 local = parent.InverseTransformPoint(bottomWorld);
            float pxPerUnit = (ScreenY(parent.TransformPoint(local + Vector3.up * 100f), subHolder) - boxBottomPx) / 100f;
            if (pxPerUnit <= 0.0001f) return 0f;
            float need = (talkTopPx - boxBottomPx) / pxPerUnit + subLift + 6f;
            return need > 0f ? need : 0f;
        }

        // Voice chat is pointless when both players share one screen: the push-to-talk hint is hidden during split.
        void HidePushToTalk(bool hide) {
            var ui = UIManager.Instance;
            if (subPtt == null && ui != null) {
                // Scenes spell it "Push to Talk Panel" / "Push to talk Panel".
                var noise = ui.transform.Find("UI Noise");
                if (noise != null)
                    for (int i = 0; i < noise.childCount; i++) {
                        var c = noise.GetChild(i);
                        if (string.Equals(c.name, "Push to Talk Panel", StringComparison.OrdinalIgnoreCase)) { subPtt = c; break; }
                    }
            }
            if (subPtt == null) return;
            if (hide) { if (subPtt.gameObject.activeSelf) { subPtt.gameObject.SetActive(false); subPttHidden = true; } }
            else if (subPttHidden) {
                subPttHidden = false;
                // Stock hides the panel itself on disconnect: only give it back while a session is still up.
                var nm = NetworkManager.Singleton;
                if (nm != null && nm.IsListening) subPtt.gameObject.SetActive(true);
            }
        }

        // Local two-seat session (split live, chapter intros, pause menu, credits): nobody to talk to over voice chat.
        internal static bool localSplitHost;
        static bool LocalTwoSeatUi() {
            var nm = NetworkManager.Singleton;
            if (nm == null || !nm.IsListening) { localSplitHost = false; return false; }
            if (SplitView.Present) return true;
            if (self == null || !self.BridgeEnabled || !IsLocalOnly(nm)) return false;
            return TwoSeatSession || localSplitHost;
        }

        static float ScreenY(Vector3 world, Transform onCanvas) {
            var c = onCanvas.GetComponentInParent<Canvas>();
            Camera cam = null;
            if (c != null) { c = c.rootCanvas; if (c.renderMode != RenderMode.ScreenSpaceOverlay) cam = c.worldCamera; }
            return RectTransformUtility.WorldToScreenPoint(cam, world).y;
        }

        void BuildSubtitleCopy() {
            var go = Instantiate(subHolder.gameObject, subHolder.parent, false);
            go.name = "Dialogues Holder (second half)";
            // Display only: drop every script (the dialogue system must not find a second subtitle panel).
            foreach (var mb in go.GetComponentsInChildren<MonoBehaviour>(true)) {
                if (mb is Graphic || mb is LayoutGroup || mb is ContentSizeFitter || mb is LayoutElement || mb is Mask || mb is RectMask2D) continue;
                DestroyImmediate(mb);
            }
            subCopy = go.GetComponent<RectTransform>();
            subPairs.Clear();
            Pair(subHolder, subCopy);
        }
        void Pair(Transform a, Transform b) {
            subPairs.Add(new KeyValuePair<Transform, Transform>(a, b));
            int n = Mathf.Min(a.childCount, b.childCount);
            for (int i = 0; i < n; i++) Pair(a.GetChild(i), b.GetChild(i));
        }

        void MirrorSubtitles() {
            for (int i = 0; i < subPairs.Count; i++) {
                var a = subPairs[i].Key; var b = subPairs[i].Value;
                if (a == null || b == null) { RebuildSubtitles(); return; }
                if (i > 0 && b.gameObject.activeSelf != a.gameObject.activeSelf) b.gameObject.SetActive(a.gameObject.activeSelf);
                if (!a.gameObject.activeInHierarchy) continue;
                var ra = a as RectTransform; var rb = b as RectTransform;
                if (ra != null && rb != null && i > 0) { rb.sizeDelta = ra.sizeDelta; rb.anchoredPosition = ra.anchoredPosition; }
                var ta = a.GetComponent<TMP_Text>();
                if (ta != null) {
                    var tb = b.GetComponent<TMP_Text>();
                    if (tb != null) {
                        if (tb.text != ta.text) tb.text = ta.text;
                        tb.maxVisibleCharacters = ta.maxVisibleCharacters;
                        tb.color = ta.color; tb.alpha = ta.alpha;
                        if (tb.enabled != ta.enabled) tb.enabled = ta.enabled;
                    }
                    continue;
                }
                var ga = a.GetComponent<Graphic>();
                if (ga != null) { var gb = b.GetComponent<Graphic>(); if (gb != null) { gb.color = ga.color; if (gb.enabled != ga.enabled) gb.enabled = ga.enabled; } }
                var ca = a.GetComponent<CanvasGroup>();
                if (ca != null) { var cb = b.GetComponent<CanvasGroup>(); if (cb != null) cb.alpha = ca.alpha; }
            }
        }
        void RebuildSubtitles() {
            if (subCopy != null) Destroy(subCopy.gameObject);
            subCopy = null; subPairs.Clear();
        }
        void RestoreSubtitles() {
            if (subHolder != null && subShifted) { subHolder.anchoredPosition = subHolderPos; subShifted = false; }
            subLift = 0f;
            HidePushToTalk(LocalTwoSeatUi());
            if (subCopy != null && subCopy.gameObject.activeSelf) subCopy.gameObject.SetActive(false);
        }
    }
}
