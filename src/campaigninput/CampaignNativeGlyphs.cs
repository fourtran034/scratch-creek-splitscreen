using System.Reflection;
using HarmonyLib;
using UnityEngine;
using UnityEngine.InputSystem;
using UnityEngine.InputSystem.LowLevel;

namespace ScratchCreek.LocalCoop {
    // GameInput switches its single "current device" (key glyphs of the whole stock HUD, gamepad look scaling) on
    // ANY input event. In split the second player's keyboard/pad kept flipping the first player's prompts to the
    // wrong glyphs (e.g. "F Start conversation" for a gamepad player). During split gameplay only the first
    // seat's own devices may become current; the second seat's widgets are drawn for its device by the mod.
    public sealed partial class CampaignInputBridge {
        void BindNativeGlyphs(Harmony hooks, BindingFlags flags) {
            var m = AccessTools.DeclaredMethod(typeof(GameInput), "OnInputEvent", new[] { typeof(InputEventPtr), typeof(InputDevice) });
            if (m == null) { gateNotes.Add("native glyphs: GameInput.OnInputEvent missing"); return; }
            hooks.Patch(m, prefix: new HarmonyMethod(typeof(CampaignInputBridge).GetMethod(nameof(NativeDeviceEventPrefix), flags)));
        }

        static bool NativeDeviceEventPrefix(InputDevice device) {
            var b = self;
            if (b == null || !SplitView.Active || device == null || !b.SeatFilterReady) return true;
            if (Cursor.lockState != CursorLockMode.Locked) return true; // menus/pause: stock behaviour
            return b.NativeSeatOwns(device);
        }
        // Menus and dialogue choices unlock the cursor and leave the stock "current device" on whatever was
        // pressed last (often the second seat's keyboard/mouse). After the cursor locks again nothing flips it
        // back until the first seat touches its own device, so a pad player kept reading "[F] Start conversation"
        // and its look was zeroed (GameInput drops look from a non-current device). Hand it back on relock.
        static readonly FieldInfo NativeCurrentDevice = AccessTools.Field(typeof(GameInput), "currentDevice");
        int nativeDeviceRestores;
        void EnforceNativeDevice() {
            if (!SplitView.Active || !SeatFilterReady || NativeCurrentDevice == null) return;
            if (Cursor.lockState != CursorLockMode.Locked) return;
            var gi = GameInput.Instance;
            if (gi == null) return;
            var cur = NativeCurrentDevice.GetValue(gi) as InputDevice;
            if (cur != null && NativeSeatOwns(cur)) { RefreshNativeTalkGlyph(cur); return; }
            InputDevice pick = null;
            for (int i = 0; i < written.Length; i++) {
                var dv = written[i];
                if (dv == null || !dv.added) continue;
                if (pick == null || dv is Gamepad || (dv is Keyboard && !(pick is Gamepad))) pick = dv;
            }
            if (pick == null || ReferenceEquals(pick, cur)) return;
            NativeCurrentDevice.SetValue(gi, pick);
            GameInput.ControlSchemeChanged?.Invoke();
            if (nativeDeviceRestores++ < 5) Logger.LogInfo("Native glyphs: current device handed back to the first seat (" + pick.name + ", was " + (cur == null ? "none" : cur.name) + ").");
        }
        // The stock "Start conversation" label picks its glyph when it is enabled. Seen in chapter 1: armed from the
        // second seat's scope it came up with the keyboard key on a pad player's half. Repaint it once for the first
        // seat's device whenever it appears (and a moment later, after its own Start()).
        bool talkGlyphWasOn; float talkGlyphRepaintAt = -1f; int talkGlyphLogs;
        void RefreshNativeTalkGlyph(InputDevice cur) {
            var ui = UIManager.Instance;
            var talk = ui == null || TalkTextField == null ? null : TalkTextField.GetValue(ui) as GameObject;
            bool on = talk != null && talk.activeInHierarchy;
            if (on && !talkGlyphWasOn) talkGlyphRepaintAt = Time.unscaledTime + 0.15f;
            talkGlyphWasOn = on;
            if (!on || talkGlyphRepaintAt < 0f || Time.unscaledTime < talkGlyphRepaintAt) return;
            talkGlyphRepaintAt = -1f;
            foreach (var c in talk.GetComponentsInChildren<GameInputControlsText>(true)) {
                if (c == null || !c.enabled) continue;
                var m = AccessTools.Method(typeof(GameInputControlsText), "OnControlSchemeChanged");
                try { m?.Invoke(c, null); } catch { }
            }
            if (talkGlyphLogs++ < 5) Logger.LogInfo("Native glyphs: talk prompt repainted for " + cur.name + ".");
        }
    }
}
