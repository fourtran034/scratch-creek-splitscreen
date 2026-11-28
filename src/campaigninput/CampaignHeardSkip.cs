using System;
using System.Collections.Generic;
using System.Reflection;
using HarmonyLib;
using TMPro;
using UnityEngine;
using UnityEngine.SceneManagement;

namespace ScratchCreek.LocalCoop {
    // Skip lines already heard (split-screen only, SkipHeardDialogue = true).
    // A death restarts a scene without reloading it, and the same conversation plays again line by line. A line that was
    // already shown in this load of the chapter can be skipped by HOLDING the stock "skip dialogues" key (the one the
    // game itself uses for its own skip in the last chapter: keyboard F / pad right stick) on either seat. Skipping is the
    // dialogue system's own continue (ConversationView.HandleContinueButtonClick): the line ends normally, so every
    // line-end event, entry script and pause still runs. New lines and reply choices are never skipped. While such a line
    // is up, a small hint in the game's prompt font sits under the subtitles of each half.
    public sealed partial class CampaignInputBridge {
        static BepInEx.Configuration.ConfigEntry<bool> skipHeardDialogue;
        static readonly HashSet<long> heardLines = new HashSet<long>();
        static int heardScene = int.MinValue;
        static bool heardLineUp;
        static long heardLineKey;
        static int heardSkipped;
        static Type dmType;
        static PropertyInfo dmInstanceProp, dmViewProp;
        static MethodInfo viewContinueMethod;
        float heardHoldStart = -1f, heardNextSkip;
        TMP_Text heardHintFirst, heardHintSecond;
        UIManager heardHintOwner;
        const float HeardHoldSeconds = 0.6f;

        void BindHeardSkip(Harmony hooks, BindingFlags flags) {
            skipHeardDialogue = Config.Bind("CampaignInput", "SkipHeardDialogue", true,
                "Split-screen: a dialogue line already heard in this load of the chapter (e.g. after a death) can be skipped by holding F (keyboard) or the right stick (pad). New lines are never skipped. false = stock.");
            dmType = AccessTools.TypeByName("PixelCrushers.DialogueSystem.DialogueManager");
            var viewType = AccessTools.TypeByName("PixelCrushers.DialogueSystem.ConversationView");
            var start = viewType == null ? null : AccessTools.Method(viewType, "StartSubtitle");
            var finish = viewType == null ? null : AccessTools.Method(viewType, "FinishSubtitle");
            var responses = viewType == null ? null : AccessTools.Method(viewType, "StartResponses");
            viewContinueMethod = viewType == null ? null : AccessTools.Method(viewType, "HandleContinueButtonClick", Type.EmptyTypes);
            dmInstanceProp = dmType == null ? null : AccessTools.Property(dmType, "instance");
            if (start == null || finish == null || viewContinueMethod == null || dmInstanceProp == null) { gateNotes.Add("heard-line skip: dialogue view methods missing"); return; }
            // Prefix: the line is marked before the body runs, so a line that ends inside StartSubtitle itself
            // (FinishSubtitle called synchronously) clears the mark again instead of leaving it up.
            hooks.Patch(start, prefix: new HarmonyMethod(typeof(CampaignInputBridge).GetMethod(nameof(HeardStartSubtitlePrefix), flags)));
            hooks.Patch(finish, prefix: new HarmonyMethod(typeof(CampaignInputBridge).GetMethod(nameof(HeardFinishSubtitlePrefix), flags)));
            if (responses != null) hooks.Patch(responses, prefix: new HarmonyMethod(typeof(CampaignInputBridge).GetMethod(nameof(HeardFinishSubtitlePrefix), flags)));
            var toggle = AccessTools.DeclaredMethod(typeof(Flashlight), "GameInput_OnFlashlightToggle");
            if (toggle != null) hooks.Patch(toggle, prefix: new HarmonyMethod(typeof(CampaignInputBridge).GetMethod(nameof(HeardFlashlightPrefix), flags)));
        }

        static void HeardScene() {
            int h = SceneManager.GetActiveScene().handle;
            if (h == heardScene) return;
            heardScene = h; heardLines.Clear(); heardLineUp = false; heardSkipped = 0;
        }

        static FieldInfo subEntryField, subTextField, entryConvField, entryIdField;
        static PropertyInfo textProp;
        static int heardSeenLogged;

        static void HeardStartSubtitlePrefix(object subtitle) {
            try {
                HeardScene();
                heardLineUp = false;
                if (subtitle == null) return;
                var t = subtitle.GetType();
                if (subEntryField == null) subEntryField = AccessTools.Field(t, "dialogueEntry");
                if (subTextField == null) subTextField = AccessTools.Field(t, "formattedText");
                var entry = subEntryField?.GetValue(subtitle);
                var ft = subTextField?.GetValue(subtitle);
                // FormattedText.text is a property ({ get; set; }), not a field.
                if (ft != null && textProp == null) textProp = AccessTools.Property(ft.GetType(), "text");
                string text = ft == null || textProp == null ? null : textProp.GetValue(ft, null) as string;
                if (entry == null || string.IsNullOrEmpty(text)) return;
                if (entryConvField == null) entryConvField = AccessTools.Field(entry.GetType(), "conversationID");
                if (entryIdField == null) entryIdField = AccessTools.Field(entry.GetType(), "id");
                int conv = Convert.ToInt32(entryConvField?.GetValue(entry) ?? 0);
                int id = Convert.ToInt32(entryIdField?.GetValue(entry) ?? 0);
                long key = ((long)conv << 32) | (uint)id;
                heardLineKey = key;
                // Already shown in this load of the chapter: skippable. Otherwise remember it.
                if (!heardLines.Add(key)) {
                    heardLineUp = true;
                    if (heardSeenLogged++ < 3) self?.Logger.LogInfo("Heard-line skip: line " + conv + "/" + id + " was already shown in this load - hold the skip key to skip it.");
                }
            } catch (Exception ex) { self?.WarnOnce("Heard-line tracking failed: " + ex.Message); }
        }

        static void HeardFinishSubtitlePrefix() { heardLineUp = false; }

        // While a heard line can be skipped the shared key skips it; it must not also toggle a flashlight.
        // Split: the stock toggle listens to the first seat's key and flips EVERY flashlight that is in a hand, so the
        // first player's key also switched the second player's light, and the second player's own key did nothing.
        // Each seat's key now switches only the light in that seat's own hand (SecondSeatFlashlight below).
        static readonly FieldInfo FlashHolderField = AccessTools.Field(typeof(Flashlight), "firstPersonController");
        static readonly MethodInfo FlashToggleMethod = AccessTools.DeclaredMethod(typeof(Flashlight), "GameInput_OnFlashlightToggle");
        static bool secondSeatFlashToggle;
        static bool flashUndoing;
        static readonly List<KeyValuePair<Flashlight, float>> heardFlashToggles = new List<KeyValuePair<Flashlight, float>>();
        static bool HeardFlashlightPrefix(Flashlight __instance) {
            if (flashUndoing) return true;
            bool allowed = true;
            if (SplitView.Active && self != null && __instance != null && HandlerItemField != null) {
                // The item's own controller field is the stock "local player" one, not the real holder: ask the second
                // seat's hand instead.
                var second = self.secondaryTransform == null ? null : self.secondaryTransform.GetComponent<InteractionHandler>();
                if (second == null) allowed = !secondSeatFlashToggle;
                else allowed = ReferenceEquals(HandlerItemField.GetValue(second), __instance) == secondSeatFlashToggle;
            }
            // The same key is "hold to skip a heard line". The light used to be blocked for as long as a heard line was
            // up - with a thought that repeats every few seconds (chapter 5) that meant no light at all in the dark.
            // A tap still switches the light (its stock job); if the press turns into a skip hold, the light is
            // switched back (UndoHeardFlashToggles).
            if (allowed && __instance != null && SkipHeardActive() && heardLineUp && ConversationActive())
                heardFlashToggles.Add(new KeyValuePair<Flashlight, float>(__instance, Time.unscaledTime));
            return allowed;
        }
        static void UndoHeardFlashToggles() {
            if (heardFlashToggles.Count == 0 || FlashToggleMethod == null) { heardFlashToggles.Clear(); return; }
            float now = Time.unscaledTime;
            flashUndoing = true;
            try {
                foreach (var kv in heardFlashToggles)
                    if (kv.Key != null && now - kv.Value < HeardHoldSeconds + 0.6f) FlashToggleMethod.Invoke(kv.Key, null);
            } catch (Exception ex) { self?.WarnOnce("Heard-line skip: light restore failed: " + (ex.InnerException ?? ex).Message); }
            finally { flashUndoing = false; heardFlashToggles.Clear(); }
        }

        void SecondSeatFlashlight(InteractionHandler handler) {
            if (handler == null || FlashToggleMethod == null || HandlerItemField == null) return;
            var light = HandlerItemField.GetValue(handler) as Flashlight;
            if (light == null) return;
            secondSeatFlashToggle = true;
            try {
                FlashToggleMethod.Invoke(light, null);
                Logger.LogInfo("Second-seat flashlight " + (light.IsOn() ? "on" : "off") + ".");
            } catch (Exception ex) { WarnOnce("Second-seat flashlight failed: " + (ex.InnerException ?? ex).Message); }
            finally { secondSeatFlashToggle = false; }
        }

        static bool SkipHeardActive() => skipHeardDialogue != null && skipHeardDialogue.Value && SplitView.Active;

        // Second seat: a keyboard F press during a heard line is the skip key, not "talk to the NPC in front of me".
        internal static bool HeardSkipOwnsTalkKey => SkipHeardActive() && ((heardLineUp && ConversationActive()) || StockSkipUp());

        static readonly FieldInfo BhSkipOnInputField = AccessTools.Field(typeof(GameplayManagerBillsHouse), "skipOnInput");
        // The last chapter has its own "skip dialogues" prompt on replays (same key, whole scene): that one wins.
        static bool StockSkipUp() {
            try { var gm = GameplayManager.Instance as GameplayManagerBillsHouse; return gm != null && BhSkipOnInputField != null && (bool)BhSkipOnInputField.GetValue(gm); }
            catch { return false; }
        }

        void UpdateHeardSkip() {
            HeardScene();
            UpdateStockSkipForSecondSeat(SkipHeardActive() && StockSkipUp());
            if (heardLineUp && !ConversationActive()) heardLineUp = false;
            bool up = SkipHeardActive() && heardLineUp && ConversationActive() && !StockSkipUp();
            ShowHeardHints(up);
            if (!up) { heardHoldStart = -1f; heardFlashToggles.Clear(); return; }
            bool held = false;
            try { held = (native != null && native.Player.Flashlight.IsPressed()) || (other != null && other.Player.Flashlight.IsPressed()); } catch { }
            if (!held) { heardHoldStart = -1f; heardFlashToggles.Clear(); return; }
            float now = Time.unscaledTime;
            if (heardHoldStart < 0f) { heardHoldStart = now; return; }
            if (now - heardHoldStart < HeardHoldSeconds || now < heardNextSkip) return;
            heardNextSkip = now + 0.25f;
            try {
                var dm = dmInstanceProp.GetValue(null, null);
                if (dmViewProp == null && dm != null) dmViewProp = AccessTools.Property(dm.GetType(), "conversationView") ?? AccessTools.Property(dm.GetType(), "ConversationView");
                var view = dm == null || dmViewProp == null ? null : dmViewProp.GetValue(dm, null);
                if (view == null) return;
                heardLineUp = false;
                UndoHeardFlashToggles();
                viewContinueMethod.Invoke(view, null);
                heardSkipped++;
                if (heardSkipped == 1 || heardSkipped % 10 == 0) Logger.LogInfo("Heard-line skip: " + heardSkipped + " line(s) skipped in this load (entry " + (heardLineKey & 0xffffffff) + ").");
            } catch (Exception ex) { WarnOnce("Heard-line skip failed: " + (ex.InnerException ?? ex).Message); }
        }

        // The last chapter's own skip ("skip dialogues", shown after a death) listens to the stock flashlight key
        // of the first seat only and prints its prompt on the first half only. Online either player can use it,
        // so the second seat gets the same prompt on its half and its own key (F / right stick) presses it.
        static readonly MethodInfo BhSkipPressedMethod = AccessTools.Method(typeof(GameplayManagerBillsHouse), "SkipPressed");
        static UnityEngine.Localization.LocalizedString stockSkipText;
        bool stockSkipMirrored;
        void UpdateStockSkipForSecondSeat(bool up) {
            if (!up) {
                if (stockSkipMirrored && ReferenceEquals(secondaryControls, stockSkipText)) secondaryControls = null;
                stockSkipMirrored = false;
                return;
            }
            if (stockSkipText == null) stockSkipText = new UnityEngine.Localization.LocalizedString("Controls", "SkipDialogues");
            if (EmptyLocalized(secondaryControls) || ReferenceEquals(secondaryControls, stockSkipText)) {
                secondaryControls = stockSkipText;
                stockSkipMirrored = true;
            }
            bool pressed = false;
            try { pressed = other != null && other.Player.Flashlight.WasPressedThisFrame(); } catch { }
            if (!pressed || BhSkipPressedMethod == null) return;
            var gm = GameplayManager.Instance as GameplayManagerBillsHouse;
            if (gm == null) return;
            try {
                BhSkipPressedMethod.Invoke(gm, null);
                Logger.LogInfo("Stock dialogue skip pressed by the second seat.");
            } catch (Exception ex) { WarnOnce("Second-seat stock skip failed: " + (ex.InnerException ?? ex).Message); }
        }

        void ShowHeardHints(bool show) {
            if (!show) {
                if (heardHintFirst != null && heardHintFirst.gameObject.activeSelf) heardHintFirst.gameObject.SetActive(false);
                if (heardHintSecond != null && heardHintSecond.gameObject.activeSelf) heardHintSecond.gameObject.SetActive(false);
                return;
            }
            var ui = UIManager.Instance;
            if (ui == null) return;
            if (heardHintOwner != ui || heardHintFirst == null || heardHintSecond == null) {
                if (heardHintFirst != null) Destroy(heardHintFirst.gameObject);
                if (heardHintSecond != null) Destroy(heardHintSecond.gameObject);
                heardHintFirst = heardHintSecond = null;
                var style = ControlsTextField == null ? null : ControlsTextField.GetValue(ui) as TMP_Text;
                var noise = ui.transform.Find("UI Noise") as RectTransform;
                if (style == null || noise == null) return;
                heardHintOwner = ui;
                heardHintFirst = MakeHeardHint(style, noise, 0.25f);
                heardHintSecond = MakeHeardHint(style, noise, 0.75f);
            }
            bool firstPad = gamepadCharacter != null && gamepadCharacter.Value == nativeSeat;
            SetHeardHint(heardHintFirst, firstPad);
            SetHeardHint(heardHintSecond, SecondaryUsesGamepad());
        }

        static TMP_Text MakeHeardHint(TMP_Text style, RectTransform parent, float x) {
            var go = new GameObject("Heard Line Skip Hint", typeof(RectTransform));
            go.layer = style.gameObject.layer;
            var rt = (RectTransform)go.transform;
            rt.SetParent(parent, false);
            rt.anchorMin = rt.anchorMax = new Vector2(x, 0f);
            rt.pivot = new Vector2(0.5f, 0f);
            rt.sizeDelta = new Vector2(760f, 34f);
            rt.anchoredPosition = new Vector2(0f, 12f);
            var tmp = go.AddComponent<TextMeshProUGUI>();
            tmp.font = style.font;
            tmp.fontSharedMaterial = style.fontSharedMaterial;
            tmp.spriteAsset = style.spriteAsset;
            tmp.fontSize = style.fontSize * 0.72f;
            tmp.color = new Color(1f, 1f, 1f, 0.72f);
            tmp.alignment = TextAlignmentOptions.Center;
            tmp.richText = true;
            tmp.enableWordWrapping = false;
            tmp.raycastTarget = false;
            go.SetActive(false);
            return tmp;
        }

        static readonly Dictionary<bool, string> heardGlyphs = new Dictionary<bool, string>();
        static string HeardGlyph(bool pad) {
            if (heardGlyphs.TryGetValue(pad, out var g)) return g;
            string text = null;
            try { text = Localize(new UnityEngine.Localization.LocalizedString("Controls", "SkipDialogues"), pad); } catch { }
            var m = text == null ? null : System.Text.RegularExpressions.Regex.Match(text, "<sprite[^>]*>");
            g = m != null && m.Success ? m.Value : (pad ? "<sprite name=\"Gamepad_RS\">" : "<sprite name=\"F\">");
            heardGlyphs[pad] = g;
            return g;
        }

        static void SetHeardHint(TMP_Text t, bool pad) {
            if (t == null) return;
            string glyph = HeardGlyph(pad);
            string line = ModText($"Удерживайте {glyph}, чтобы пропустить", $"Hold {glyph} to skip");
            if (t.text != line) t.text = line;
            if (!t.gameObject.activeSelf) t.gameObject.SetActive(true);
            t.transform.SetAsLastSibling();
        }
    }
}
