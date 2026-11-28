using BepInEx.Configuration;
using Unity.Netcode;
using UnityEngine;
using UnityEngine.InputSystem;
using UnityEngine.SceneManagement;

namespace ScratchCreek.LocalCoop
{
    public sealed partial class CampaignInputBridge
    {
        ConfigEntry<bool> hidPadEnabled, holtekEnabled, showHidStatus;
        HoltekJoystick holtek;
        bool showHoltek;
        string lastHidMessage;
        void BindHoltek()
        {
            hidPadEnabled = Config.Bind("CampaignInput", "UseHidJoystick", false,
                "Any single native HID joystick (sticks only): F6 calibration, F10 cancels. No drivers, no per-model match.");
            // Kept so existing configuration files keep working; either key enables the HID path.
            holtekEnabled = Config.Bind("CampaignInput", "UseHoltekJoystick", false,
                "Legacy alias of UseHidJoystick, kept for existing configs. Either true enables the HID joystick path.");
            showHidStatus = Config.Bind("CampaignInput", "ShowHidStatus", false,
                "Draw the HID pad status banner on screen. The same text is always written to the log.");
        }
        bool HoltekSelected => (hidPadEnabled != null && hidPadEnabled.Value) || (holtekEnabled != null && holtekEnabled.Value);
        // A calibrated HID joystick wins; otherwise fall back to any ordinary Gamepad (stock path).
        Gamepad SelectedPad()
        {
            var hid = holtek?.Usable;
            if (hid != null) return hid;
            var stock = Gamepad.current;
            return stock is HoltekSmokePad ? null : stock;
        }
        void UpdateHoltek()
        {
            if (!HoltekSelected) { RemoveHoltek(); return; }
            var scene = SceneManager.GetActiveScene();
            var n = NetworkManager.Singleton;
            var actor = IsLocalOnly(n) ? FindNativePlayer(n) : null;
            bool walking = scene.name == "Suburb" && TestMode.enabled && actor && actor.isActiveAndEnabled &&
                !actor.IsPlayerPaused() && actor.GetCurrentSeat() == null && n && !n.ShutdownInProgress;
            bool calibrate = scene.name == "MainMenu";
            showHoltek = calibrate || walking;
            if (holtek == null && calibrate) holtek = new HoltekJoystick(s => Logger.LogInfo("[HIDPAD] " + s));
            holtek?.Tick(calibrate, walking);
        }
        void RemoveHoltek() { var old = holtek; holtek = null; showHoltek = false; old?.Dispose(); }
        void OnGUI()
        {
            if (Event.current.type != EventType.Repaint) return;
            DrawSecondPrompt();
            DrawSeatSelect();
            if (holtek != null && holtek.Message != lastHidMessage) { lastHidMessage = holtek.Message; Logger.LogInfo("[HIDPAD] " + lastHidMessage); }
            if (showHidStatus == null || !showHidStatus.Value || !showHoltek || holtek == null) return;
            var rect = new Rect(12, 12, Mathf.Max(220, Mathf.Min(Screen.width - 24, 840)), 48);
            GUI.Box(rect, GUIContent.none);
            GUI.Label(new Rect(rect.x + 8, rect.y + 4, rect.width - 16, rect.height - 8), "HID PAD | " + holtek.Message);
        }
    }
}
