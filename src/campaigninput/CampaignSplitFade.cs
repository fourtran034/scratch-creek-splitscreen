using System.Collections;
using System.Reflection;
using HarmonyLib;
using UnityEngine;
using UnityEngine.UI;

namespace ScratchCreek.LocalCoop {
    // Sitting down, getting up and short teleports dip the screen to black with
    // UIManager.FadeInOutBlackPanel. In split screen that must only darken the half of the player
    // who triggered it: each half gets its own copy of the stock black panel.
    public sealed partial class CampaignInputBridge {
        static readonly FieldInfo HalfFadeSourceField = AccessTools.DeclaredField(typeof(UIManager), "blackPanel");
        static readonly Image[] halfFades = new Image[2];
        static readonly Coroutine[] halfFadeRuns = new Coroutine[2];
        static UIManager halfFadeOwner;

        void BindSplitFade(Harmony hooks, BindingFlags flags) {
            var method = AccessTools.DeclaredMethod(typeof(UIManager), "FadeInOutBlackPanel", new[] { typeof(float), typeof(float) });
            if (method == null || HalfFadeSourceField == null) { Logger.LogWarning("Split fade: stock black panel not found."); return; }
            hooks.Patch(method, prefix: new HarmonyMethod(typeof(CampaignInputBridge).GetMethod(nameof(HalfFadePrefix), flags)));
        }

        static bool HalfFadePrefix(UIManager __instance, float __0, float __1) {
            if (!SplitView.Active || self == null || __instance == null) return true;
            int side = InSecondaryScope ? 1 : 0;
            var image = HalfFade(__instance, side);
            if (image == null) return true;
            if (halfFadeRuns[side] != null) self.StopCoroutine(halfFadeRuns[side]);
            halfFadeRuns[side] = self.StartCoroutine(HalfFadeRun(image, __0, __1, side));
            return false;
        }

        static Image HalfFade(UIManager ui, int side) {
            if (!ReferenceEquals(halfFadeOwner, ui)) {
                for (int i = 0; i < halfFades.Length; i++) { if (halfFades[i] != null) Object.Destroy(halfFades[i].gameObject); halfFades[i] = null; halfFadeRuns[i] = null; }
                halfFadeOwner = ui;
            }
            if (halfFades[side] != null) return halfFades[side];
            var source = HalfFadeSourceField.GetValue(ui) as Image;
            if (source == null || source.transform.parent == null) return null;
            var copy = new GameObject(side == 0 ? "Black Panel (left)" : "Black Panel (right)", typeof(RectTransform), typeof(CanvasRenderer), typeof(Image));
            copy.layer = source.gameObject.layer;
            var rect = copy.GetComponent<RectTransform>();
            rect.SetParent(source.transform.parent, false);
            rect.SetSiblingIndex(source.transform.GetSiblingIndex() + 1);
            rect.anchorMin = new Vector2(side * 0.5f, 0f);
            rect.anchorMax = new Vector2(side * 0.5f + 0.5f, 1f);
            rect.offsetMin = Vector2.zero; rect.offsetMax = Vector2.zero;
            rect.localScale = Vector3.one;
            var image = copy.GetComponent<Image>();
            image.sprite = source.sprite;
            image.material = source.material;
            image.raycastTarget = false;
            image.color = new Color(0f, 0f, 0f, 0f);
            halfFades[side] = image;
            return image;
        }

        // Same timing as the stock FadeInOutWait: fade in, hold for the delay, fade out.
        static IEnumerator HalfFadeRun(Image image, float fade, float hold, int side) {
            var color = Color.black;
            float span = Mathf.Max(fade, 0.001f);
            for (float t = 0f; t < span; t += Time.deltaTime) {
                if (image == null) yield break;
                color.a = Mathf.Clamp01(t / span); image.color = color;
                yield return null;
            }
            if (image == null) yield break;
            color.a = 1f; image.color = color;
            for (float t = 0f; t < hold; t += Time.deltaTime) yield return null;
            for (float t = 0f; t < span; t += Time.deltaTime) {
                if (image == null) yield break;
                color.a = 1f - Mathf.Clamp01(t / span); image.color = color;
                yield return null;
            }
            if (image != null) { color.a = 0f; image.color = color; }
            halfFadeRuns[side] = null;
        }
    }
}
