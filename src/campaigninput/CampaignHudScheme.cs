using System.Reflection;
using HarmonyLib;
using TMPro;
using UnityEngine;
using UnityEngine.Localization;

namespace ScratchCreek.LocalCoop {
    // Prompt routing. The stock HUD prompt is a single label on the primary half, and gameplay
    // objects write into it from many places. Anything the second seat triggers must land on the
    // second seat's clone instead, otherwise the keyboard player reads "get up" over Marcus' view.
    public sealed partial class CampaignInputBridge {
        static readonly MethodInfo UpdateControlsTextMethod = AccessTools.DeclaredMethod(typeof(UIManager), "UpdateControlsText", System.Type.EmptyTypes);
        static readonly MethodInfo SetControlsMethod = AccessTools.DeclaredMethod(typeof(UIManager), "SetContorlsString", new[] { typeof(LocalizedString) });
        static readonly FieldInfo ControlsTextField = typeof(UIManager).GetField("controlsText", BindingFlags.Instance | BindingFlags.NonPublic | BindingFlags.Public);

        Transform secondaryTransform;
        bool seatPromptSecondary;
        int seatPromptFrame;
        // The seat writes its prompt from a coroutine after a fade, so the flag must outlive the Interacted
        // call, but not forever: a refused/ignored seat interaction never writes a prompt and the flag used to
        // stay armed until Marcus's next unrelated prompt landed on the second half.
        const int SeatPromptWindowFrames = 180;

        internal static CampaignInputBridge Instance => self;
        internal BepInEx.Configuration.ConfigEntry<bool> Armed => armed;
        internal BepInEx.Configuration.ConfigEntry<CampaignSeat> PadSeat => gamepadCharacter;

        internal void SwapPadSeat() {
            var next = gamepadCharacter.Value == CampaignSeat.Marcus ? CampaignSeat.Tessa : CampaignSeat.Marcus;
            gamepadCharacter.Value = next;
            gamepadCharacter.ConfigFile.Save();
            Logger.LogInfo("Seat swap: gamepad seat is now " + next + ".");
        }

        void BindControlsScheme(Harmony hooks, BindingFlags flags) {
            if (UpdateControlsTextMethod != null && ControlsTextField != null)
                hooks.Patch(UpdateControlsTextMethod,
                    postfix: new HarmonyMethod(typeof(CampaignInputBridge).GetMethod(nameof(ControlsTextPostfix), flags)));
            if (SetControlsMethod != null)
                hooks.Patch(SetControlsMethod,
                    prefix: new HarmonyMethod(typeof(CampaignInputBridge).GetMethod(nameof(ControlsStringPrefix), flags)));
            if (SeatInteractedMethod != null)
                hooks.Patch(SeatInteractedMethod,
                    prefix: new HarmonyMethod(typeof(CampaignInputBridge).GetMethod(nameof(SeatInteractedPrefix), flags)));
        }

        // Pad seat: repaint the stock prompt with the pad wording the game itself would pick on a pad.
        static void ControlsTextPostfix(UIManager __instance) {
            if (!SplitView.Active || __instance == null || self == null) return;
            if (self.gamepadCharacter == null || self.gamepadCharacter.Value != self.nativeSeat) return;
            var value = __instance.GetControlsText();
            if (value == null || value.IsEmpty) return;
            var text = Localize(value, true);
            var label = ControlsTextField.GetValue(__instance) as TMP_Text;
            if (label != null && !string.IsNullOrEmpty(text)) label.text = text;
        }

        // One-shot repaints are not enough: prompts are written before/after the split flips and the
        // scheme is global, so the pad seat keeps re-reading its keyboard wording. Hold the pad text.
        void EnforcePadPrompt() {
            if (!SplitView.Active || gamepadCharacter == null || ControlsTextField == null) return;
            if (gamepadCharacter.Value != nativeSeat) return;
            var ui = UIManager.Instance;
            if (ui == null) return;
            var value = ui.GetControlsText();
            if (value == null || value.IsEmpty) return;
            var label = ControlsTextField.GetValue(ui) as TMP_Text;
            if (label == null) return;
            var text = Localize(value, true);
            if (!string.IsNullOrEmpty(text) && label.text != text) label.text = text;
        }

        // A prompt produced by the second seat belongs to the second half, never to the stock label.
        static void ControlsStringPrefix(LocalizedString localizedString, ref bool __runOriginal) {
            if (self == null) return;
            bool fresh = self.seatPromptSecondary && Time.frameCount - self.seatPromptFrame <= SeatPromptWindowFrames;
            if (!fresh) self.seatPromptSecondary = false;
            // A prompt written while Tessa's own code runs (her seat coroutine is wrapped in her scope) is hers.
            if (!SplitView.Active || !(fresh || InSecondaryScope)) return;
            __runOriginal = false;
            if (localizedString == null || localizedString.IsEmpty) {
                self.seatPromptSecondary = false;
                self.SetTessaPrompt(null, false);
                return;
            }
            self.SetTessaPrompt(localizedString, self.SecondaryUsesGamepad());
            // One-shot: the seat prompt belongs to the seat interaction that produced it. Leaving the
            // flag set made every later stock prompt (from the other seat's hover) repaint this HUD.
            self.seatPromptSecondary = false;
        }

        static void SeatInteractedPrefix(InteractionHandler iHandler) {
            if (!SplitView.Active || self == null) return;
            // Inside the second seat's scope its seat coroutine is wrapped in that scope, so its prompt routes
            // itself; the time-window fallback is only for a second-seat interaction started from outside. Armed
            // here it stole the FIRST seat's prompt when both sat down within a few seconds (e.g. both coffins).
            self.seatPromptSecondary = !InSecondaryScope && iHandler != null && self.secondaryTransform != null &&
                                       iHandler.transform == self.secondaryTransform;
            self.seatPromptFrame = Time.frameCount;
        }
    }
}
