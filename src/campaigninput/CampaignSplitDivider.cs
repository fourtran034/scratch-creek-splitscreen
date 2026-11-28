using System;
using UnityEngine;
using UnityEngine.UI;

namespace ScratchCreek.LocalCoop {
    // A thin dark bar between the two halves while the split is live, like split-screen games draw it: the two
    // pictures no longer bleed into each other at the seam. It sits under every game canvas (menus, phone, fades
    // draw over it) and disappears for full-screen moments.
    public sealed partial class CampaignInputBridge {
        GameObject dividerRoot;
        RectTransform dividerBar;
        bool dividerWarned, dividerLogged;
        int dividerScreenW = -1;

        void UpdateSplitDivider() {
            bool want = SplitView.Active && !SplitView.Suspended;
            if (!want) { if (dividerRoot != null && dividerRoot.activeSelf) dividerRoot.SetActive(false); return; }
            if (dividerRoot == null) {
                dividerRoot = new GameObject("Split Divider");
                UnityEngine.Object.DontDestroyOnLoad(dividerRoot);
                var canvas = dividerRoot.AddComponent<Canvas>();
                canvas.renderMode = RenderMode.ScreenSpaceOverlay;
                canvas.sortingOrder = -100;
                var bar = new GameObject("Bar");
                bar.transform.SetParent(dividerRoot.transform, false);
                var img = bar.AddComponent<Image>();
                img.color = new Color(0.015f, 0.015f, 0.015f, 1f);
                img.raycastTarget = false;
                dividerBar = bar.GetComponent<RectTransform>();
                dividerBar.anchorMin = new Vector2(0.5f, 0f);
                dividerBar.anchorMax = new Vector2(0.5f, 1f);
                dividerBar.pivot = new Vector2(0.5f, 0.5f);
                dividerBar.anchoredPosition = Vector2.zero;
            }
            if (!dividerRoot.activeSelf) dividerRoot.SetActive(true);
            if (dividerScreenW != Screen.width && dividerBar != null) {
                dividerScreenW = Screen.width;
                float px = Mathf.Max(2f, Mathf.Round(Screen.width / 640f)); // 3 px at 1920, 2 px at 1280
                dividerBar.sizeDelta = new Vector2(px, 0f);
                if (!dividerLogged) { dividerLogged = true; Logger.LogInfo("Split divider: " + px + " px bar between the halves."); }
            }
        }

        void SafeUpdateSplitDivider() {
            try { UpdateSplitDivider(); }
            catch (Exception ex) { if (!dividerWarned) { dividerWarned = true; Logger.LogWarning("Split divider failed: " + ex.Message); } }
        }
    }
}
