using System;
using System.Collections.Generic;
using System.Reflection;
using System.Reflection.Emit;
using HarmonyLib;
using UnityEngine;

namespace ScratchCreek.LocalCoop {
    // The car and the camera sway still read the legacy Input Manager ("Vertical"/"Horizontal"/Space), which mixes the
    // keyboard and every joystick. With two people on one PC that means the passenger's W also drives the car and both
    // cameras lean when either player strafes. Both reads are redirected to the seat that owns them; outside local
    // split-screen the stock call is used unchanged.
    public sealed partial class CampaignInputBridge {
        static readonly MethodInfo LegacyGetAxis = AccessTools.Method(typeof(Input), nameof(Input.GetAxis), new[] { typeof(string) });
        static readonly MethodInfo LegacyGetKey = AccessTools.Method(typeof(Input), nameof(Input.GetKey), new[] { typeof(KeyCode) });
        static readonly FieldInfo CarDriverSeatField = AccessTools.DeclaredField(typeof(CarControllerNetworked), "driverSeat");
        static CarControllerNetworked pumpingCar;

        void BindCarInput(Harmony hooks, BindingFlags flags) {
            var pump = AccessTools.DeclaredMethod(typeof(CarControllerNetworked), "DriverInputPump", Type.EmptyTypes);
            if (pump != null && LegacyGetAxis != null && LegacyGetKey != null) {
                hooks.Patch(pump,
                    prefix: new HarmonyMethod(typeof(CampaignInputBridge).GetMethod(nameof(PumpPrefix), flags)),
                    finalizer: new HarmonyMethod(typeof(CampaignInputBridge).GetMethod(nameof(PumpFinalizer), flags)),
                    transpiler: new HarmonyMethod(typeof(CampaignInputBridge).GetMethod(nameof(CarPumpTranspiler), flags)));
            } else gateNotes.Add("car input: DriverInputPump missing");
            var sway = AccessTools.DeclaredMethod(typeof(FirstPersonController), "HandleSway", Type.EmptyTypes);
            if (sway != null) hooks.Patch(sway, transpiler: new HarmonyMethod(typeof(CampaignInputBridge).GetMethod(nameof(SwayTranspiler), flags)));
            else gateNotes.Add("sway: FirstPersonController.HandleSway missing");
        }

        static void PumpPrefix(CarControllerNetworked __instance) { pumpingCar = __instance; }
        static Exception PumpFinalizer(Exception __exception) { pumpingCar = null; return __exception; }

        static IEnumerable<CodeInstruction> CarPumpTranspiler(IEnumerable<CodeInstruction> instructions) {
            var axis = AccessTools.Method(typeof(CampaignInputBridge), nameof(DriverAxis));
            var key = AccessTools.Method(typeof(CampaignInputBridge), nameof(DriverKey));
            foreach (var ins in instructions) {
                if (ins.Calls(LegacyGetAxis)) { ins.operand = axis; }
                else if (ins.Calls(LegacyGetKey)) { ins.operand = key; }
                yield return ins;
            }
        }

        static IEnumerable<CodeInstruction> SwayTranspiler(IEnumerable<CodeInstruction> instructions) {
            var axis = AccessTools.Method(typeof(CampaignInputBridge), nameof(SwayAxis));
            foreach (var ins in instructions) {
                if (ins.Calls(LegacyGetAxis)) ins.operand = axis;
                yield return ins;
            }
        }

        static bool SplitInputActive() {
            var s = self;
            return s != null && s.BridgeEnabled && SplitView.Active && IsLocalOnly(Unity.Netcode.NetworkManager.Singleton);
        }

        // Which device the survivor in the driver's seat plays with.
        static bool DriverUsesPad(out bool known) {
            known = false;
            var car = pumpingCar;
            var seat = car == null || CarDriverSeatField == null ? null : CarDriverSeatField.GetValue(car) as CarInteractableSeat;
            if (seat == null || self == null) return false;
            var who = seat.sittingSurvivor;
            if (who != Survivor.Marcus && who != Survivor.Tessa) return false;
            known = true;
            var seatRole = who == Survivor.Tessa ? CampaignSeat.Tessa : CampaignSeat.Marcus;
            return seatRole == self.activeGamepadSeat;
        }

        static float DriverAxis(string name) {
            if (!SplitInputActive()) return Input.GetAxis(name);
            bool pad = DriverUsesPad(out var known);
            if (!known) return Input.GetAxis(name);
            bool vertical = name == "Vertical";
            if (pad) {
                var gp = self.SelectedPad();
                if (gp == null) return 0f;
                var stick = gp.leftStick.ReadValue();
                if (!vertical) return Mathf.Abs(stick.x) > 0.12f ? stick.x : 0f;
                float triggers = gp.rightTrigger.ReadValue() - gp.leftTrigger.ReadValue();
                float y = Mathf.Abs(stick.y) > 0.12f ? stick.y : 0f;
                return Mathf.Abs(triggers) > Mathf.Abs(y) ? triggers : y;
            }
            var kb = UnityEngine.InputSystem.Keyboard.current;
            if (kb == null) return 0f;
            float plus = vertical ? Held(kb.wKey, kb.upArrowKey) : Held(kb.dKey, kb.rightArrowKey);
            float minus = vertical ? Held(kb.sKey, kb.downArrowKey) : Held(kb.aKey, kb.leftArrowKey);
            return plus - minus;
        }

        static float Held(UnityEngine.InputSystem.Controls.KeyControl a, UnityEngine.InputSystem.Controls.KeyControl b) =>
            (a != null && a.isPressed) || (b != null && b.isPressed) ? 1f : 0f;

        static bool DriverKey(KeyCode code) {
            if (!SplitInputActive() || code != KeyCode.Space) return Input.GetKey(code);
            bool pad = DriverUsesPad(out var known);
            if (!known) return Input.GetKey(code);
            if (pad) { var gp = self.SelectedPad(); return gp != null && gp.buttonSouth.isPressed; }
            var kb = UnityEngine.InputSystem.Keyboard.current;
            return kb != null && kb.spaceKey.isPressed;
        }

        // Sway runs inside each actor's own Update; during the second actor's Update the mod has already swapped
        // GameInput.move for that seat's frame, so the stock move vector is the right per-seat source.
        static float SwayAxis(string name) {
            if (!SplitInputActive()) return Input.GetAxis(name);
            return name == "Horizontal" ? GameInput.move.x : name == "Vertical" ? GameInput.move.y : Input.GetAxis(name);
        }
    }
}
