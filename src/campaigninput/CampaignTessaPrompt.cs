using System;
using System.Reflection;
using TMPro;
using UnityEngine;
using UnityEngine.Localization;
using UnityEngine.Localization.Settings;
using UnityEngine.UI;

namespace ScratchCreek.LocalCoop {
    // Second copy of the stock prompt widget. Cloned from UIManager's own crosshair prompt so the
    // font, shadow, key glyphs and animation match the primary UI; placed in the right viewport.
    public sealed partial class CampaignInputBridge {
        static readonly FieldInfo HoldingTextField = typeof(BaseItem).GetField("holdingControlsText", BindingFlags.Instance | BindingFlags.NonPublic | BindingFlags.Public);
        static readonly FieldInfo CurrentItemField = typeof(InteractionHandler).GetField("currentItem", BindingFlags.Instance | BindingFlags.Public);
        static readonly FieldInfo TalkTextField = typeof(UIManager).GetField("talkText", BindingFlags.Instance | BindingFlags.NonPublic);
        static LocalizedString secondaryControls;
        bool tessaWasSitting;
        BaseItem heldPromptItem;
        float heldPromptSince;
        static LocalizedString getUpText;
        static LocalizedString GetUpText => getUpText ?? (getUpText = new LocalizedString("Controls", "GetUp"));
        static readonly FieldInfo ShowGetUpField = typeof(InteractableSeat).GetField("showGetupText", BindingFlags.Instance | BindingFlags.NonPublic);
        static readonly FieldInfo OverrideGetUpField = typeof(InteractableSeat).GetField("overrideGetUpControlsText", BindingFlags.Instance | BindingFlags.NonPublic);
        // Only used when the second seat was placed on a plain seat without the stock sit-down routine.
        // Car seats drive their own get-up line (and often forbid getting up), so they never get one here.
        static LocalizedString SeatedFallback(Interactable target) {
            var seat = target as InteractableSeat;
            if (seat == null || seat is CarInteractableSeat || !seat.GetCanGetup()) return null;
            if (ShowGetUpField != null && ShowGetUpField.GetValue(seat) is bool show && !show) return null;
            var custom = OverrideGetUpField == null ? null : OverrideGetUpField.GetValue(seat) as LocalizedString;
            return custom != null && !EmptyLocalized(custom) ? custom : GetUpText;
        }
        GameObject promptRoot;
        TMP_Text promptText;
        GameObject crossRoot, crossDot, crossCircle;
        GameObject talkRoot;
        InteractionHandler crossHandler;
        bool tessaNearby;
        UIManager promptOwner;
        LocalizedString promptValue;
        bool promptPad;

        void EnsurePromptHud() {
            var ui = UIManager.Instance;
            if (ui == null) return;
            if (promptRoot != null && promptOwner == ui && promptText != null) return;
            DestroyPromptHud();
            secondaryControls = null;
            promptOwner = ui;
            var source = typeof(UIManager).GetField("controlsTextShadow", BindingFlags.Instance | BindingFlags.NonPublic);
            var shadow = source == null ? null : source.GetValue(ui) as Image;
            if (shadow == null || shadow.transform.parent == null) return;
            var rootRect = shadow.rectTransform;
            var clone = UnityEngine.Object.Instantiate(shadow.gameObject, rootRect.parent, false);
            clone.name = "Contorls Shadow (Tessa)";
            clone.transform.SetSiblingIndex(rootRect.GetSiblingIndex() + 1);
            promptRoot = clone;
            var rect = clone.GetComponent<RectTransform>();
            rect.anchorMin = new Vector2(0.75f, rect.anchorMin.y);
            rect.anchorMax = new Vector2(0.75f, rect.anchorMax.y);
            rect.anchoredPosition = rootRect.anchoredPosition;
            var half = Mathf.Max(360f, Screen.width * 0.5f - 48f);
            rect.sizeDelta = new Vector2(half, 64f);
            promptText = clone.GetComponentInChildren<TMP_Text>(true);
            if (promptText == null) { DestroyPromptHud(); return; }
            var textRect = promptText.rectTransform;
            textRect.anchorMin = new Vector2(0f, 0f);
            textRect.anchorMax = new Vector2(1f, 1f);
            textRect.offsetMin = new Vector2(24f, 8f);
            textRect.offsetMax = new Vector2(-24f, -8f);
            promptText.alignment = TextAlignmentOptions.Center;
            promptText.text = null;
            clone.SetActive(false);
            EnsureCrosshair(ui);
            EnsureTalk(ui);
        }

        void EnsureCrosshair(UIManager ui) {
            if (crossRoot != null) return;
            var dotField = typeof(UIManager).GetField("interationDot", BindingFlags.Instance | BindingFlags.NonPublic);
            var dot = dotField == null ? null : dotField.GetValue(ui) as GameObject;
            if (dot == null || dot.transform.parent == null) return;
            var holder = dot.transform.parent;
            var clone = UnityEngine.Object.Instantiate(holder.gameObject, holder.parent, false);
            clone.name = "Crosshair Circle (Tessa)";
            clone.transform.SetSiblingIndex(holder.GetSiblingIndex() + 1);
            crossRoot = clone;
            var rect = clone.GetComponent<RectTransform>();
            rect.anchorMin = new Vector2(0.75f, rect.anchorMin.y);
            rect.anchorMax = new Vector2(0.75f, rect.anchorMax.y);
            rect.anchoredPosition = (holder as RectTransform).anchoredPosition;
            crossDot = FindChild(clone.transform, "Dot");
            crossCircle = FindChild(clone.transform, "Interactable Circle");
            clone.SetActive(true);
        }

        static GameObject FindChild(Transform root, string name) {
            foreach (var t in root.GetComponentsInChildren<Transform>(true))
                if (t.name == name) return t.gameObject;
            return null;
        }

        void EnsureTalk(UIManager ui) {
            if (talkRoot != null || TalkTextField == null) return;
            var source = TalkTextField.GetValue(ui) as GameObject;
            if (source == null || source.transform.parent == null) return;
            var clone = UnityEngine.Object.Instantiate(source, source.transform.parent, false);
            clone.name = "Talk Text (Tessa)";
            clone.transform.SetSiblingIndex(source.transform.GetSiblingIndex() + 1);
            talkRoot = clone;
            var rect = clone.GetComponent<RectTransform>();
            var sourceRect = source.transform as RectTransform;
            var canvas = clone.GetComponentInParent<Canvas>();
            float delta = canvas == null || canvas.scaleFactor <= 0.01f ? Screen.width * 0.5f : Screen.width * 0.5f / canvas.scaleFactor;
            rect.anchoredPosition = new Vector2(sourceRect.anchoredPosition.x + delta, sourceRect.anchoredPosition.y);
            clone.SetActive(false);
            Logger.LogInfo("Tessa talk widget: source=" + source.name + " active=" + source.activeInHierarchy +
                " pos=" + sourceRect.anchoredPosition + " -> " + rect.anchoredPosition + " delta=" + delta + ".");
        }

        void DriveTessaCrosshair(InteractionHandler handler) {
            if (crossRoot == null) return;
            if (!ReferenceEquals(handler, crossHandler)) {
                if (crossHandler != null) crossHandler.OnNearbyInteractableChanged -= NearbyChanged;
                crossHandler = handler;
                if (crossHandler != null) crossHandler.OnNearbyInteractableChanged += NearbyChanged;
            }
            // UpdateTessaPrompt hides the whole clone while the split is inactive (cutscene, peephole, pause);
            // nothing turned it back on, so her crosshair stayed gone until the scene reloaded.
            if (!crossRoot.activeSelf) crossRoot.SetActive(true);
            bool selected = handler != null && handler.GetSelectedInteractable() != null;
            // Stock hides the crosshair while its player reads a book or sits in a scripted moment (HideCrosshair).
            bool hidden = secondCrosshairHidden;
            if (crossDot != null) crossDot.SetActive(selected && !hidden);
            if (crossCircle != null) crossCircle.SetActive(tessaNearby && !hidden);
            // The stock talk line is the voice-chat prompt for a remote partner. There is no remote
            // partner in local split-screen, so the second copy would only show a dead key.
            if (talkRoot != null && !talkStarterSecond) talkRoot.SetActive(false);
        }

        void NearbyChanged(object sender, InteractionHandler.OnSelectedInteractableChangedEventArgs e) {
            tessaNearby = e.interactable != null;
        }

        void DestroyPromptHud() {
            if (crossHandler != null) crossHandler.OnNearbyInteractableChanged -= NearbyChanged;
            crossHandler = null;
            if (promptRoot != null) UnityEngine.Object.Destroy(promptRoot);
            if (crossRoot != null) UnityEngine.Object.Destroy(crossRoot);
            if (talkRoot != null) UnityEngine.Object.Destroy(talkRoot);
            promptRoot = null; promptText = null; promptOwner = null; promptValue = null;
            crossRoot = null; crossDot = null; crossCircle = null; talkRoot = null; tessaNearby = false;
        }

        static bool EmptyLocalized(LocalizedString value) {
            try { return value == null || value.IsEmpty; } catch { return true; }
        }

        void SetTessaPrompt(LocalizedString value, bool gamepadDevice) {
            if (!SplitView.Active) { if (promptRoot != null) promptRoot.SetActive(false); return; }
            EnsurePromptHud();
            if (promptRoot == null || promptText == null) return;
            if (value == null || EmptyLocalized(value)) { promptRoot.SetActive(false); promptValue = null; return; }
            if (promptValue != null && promptValue.Equals(value) && promptPad == gamepadDevice && promptRoot.activeSelf) return;
            promptValue = value; promptPad = gamepadDevice;
            string text = null;
            try {
                text = Localize(value, gamepadDevice);
                if (string.IsNullOrEmpty(text)) text = EmptyLocalized(value) ? null : value.GetLocalizedString();
            } catch { text = null; }
            promptText.text = string.IsNullOrEmpty(text) ? null : text;
            promptRoot.SetActive(!string.IsNullOrEmpty(promptText.text));
        }

        void UpdateTessaPrompt(InteractionHandler handler) {
            if (!SplitView.Active) {
                if (promptRoot != null) promptRoot.SetActive(false);
                if (crossRoot != null) crossRoot.SetActive(false);
                if (talkRoot != null) talkRoot.SetActive(false);
                return;
            }
            DriveTessaCrosshair(handler);
            if (handler == null) { SetTessaPrompt(null, false); return; }
            var pad = SecondaryUsesGamepad();
            if (handler.IsHolding()) {
                // Stock Door.Selected writes its knock/lock line over the holding line while a door is in focus.
                if (handler.GetSelectedInteractable() is Door heldDoor) {
                    var doorLine = DoorPromptFor(heldDoor, handler.transform.position);
                    if (doorLine != null) { PromptBranch("door while holding " + heldDoor.name); SetTessaPrompt(doorLine, pad); return; }
                }
                var item = CurrentItemField == null ? null : CurrentItemField.GetValue(handler) as BaseItem;
                var holding = item == null || HoldingTextField == null ? null : HoldingTextField.GetValue(item) as LocalizedString;
                if (!ReferenceEquals(item, heldPromptItem)) { heldPromptItem = item; heldPromptSince = Time.unscaledTime; }
                // Stock Flashlight.WaitToCloseControlsText clears the holding line 5 s after pick-up, but only on
                // the first seat's UIManager; the second seat's copy stayed up for the whole chapter.
                if (item is Flashlight && Time.unscaledTime - heldPromptSince > 5f) holding = null;
                SetTessaPrompt(holding, pad);
                return;
            }
            heldPromptItem = null;
            var fpc = handler.firstPersonController;
            // A "get up" line belongs to the seat: once the second player is on their feet (by any route,
            // including a scripted teleport that skips the stock get-up routine) it must go.
            bool sittingNow = fpc != null && fpc.IsPlayerSitting();
            if (tessaWasSitting && !sittingNow) secondaryControls = null;
            tessaWasSitting = sittingNow;
            if (!EmptyLocalized(secondaryControls)) { PromptBranch("controls " + secondaryControls.TableEntryReference); SetTessaPrompt(secondaryControls, pad); return; }
            var target = handler.GetSelectedInteractable();
            // Seated: the stock line is "get up", never the seat's own "sit" prompt.
            if (fpc != null && fpc.IsPlayerSitting()) { SetTessaPrompt(SeatedFallback(target), pad); return; }
            // Doors pick their line by which side of the door the player stands on (stock Door.Selected).
            PromptBranch(target == null ? "none" : "target " + target.name);
            if (target is Door door) { SetTessaPrompt(DoorPromptFor(door, handler.transform.position), pad); return; }
            var prompt = target == null || PromptTextField == null ? null : PromptTextField.GetValue(target) as LocalizedString;
            SetTessaPrompt(prompt, pad);
        }

        static string lastPromptBranch;
        static void PromptBranch(string b) { if (Verbose && b != lastPromptBranch) { lastPromptBranch = b; self?.Logger.LogInfo("Tessa prompt source: " + b + "."); } }

        // The second seat's prompt must match the device that seat actually owns, not "a gamepad
        // exists somewhere": a keyboard friend should read E, a pad friend RT.
        bool SecondaryUsesGamepad() {
            var devices = otherWritten;
            if (devices == null) return false;
            for (int i = 0; i < devices.Length; i++) {
                if (devices[i] is UnityEngine.InputSystem.Gamepad && !(devices[i] is HoltekSmokePad)) return true;
            }
            return false;
        }

        static string Localize(LocalizedString value, bool gamepadDevice) {
            if (value == null || value.IsEmpty) return null;
            if (!gamepadDevice) return value.GetLocalizedString();
            try {
                var key = LocalizationSettings.StringDatabase.GetTableEntry(value.TableReference, value.TableEntryReference).Entry.SharedEntry.Key.Trim();
                var entry = LocalizationSettings.StringDatabase.GetTableEntry(value.TableReference, key + ".Gamepad").Entry;
                var text = entry.GetLocalizedString();
                return string.IsNullOrEmpty(text) ? value.GetLocalizedString() : text;
            } catch { return value.GetLocalizedString(); }
        }
    }
}
