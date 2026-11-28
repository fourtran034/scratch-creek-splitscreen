using System;
using System.Reflection;
using HarmonyLib;
using UnityEngine;

namespace ScratchCreek.LocalCoop {
    // Door peepholes. Stock peeps with the door's cached "local player" (the native seat), reads the peephole look from
    // GameInput (the native seat's devices) and ends the peep when GameInput's secondary interact is released. In
    // split-screen the seat that started the peep is the one paused, looking and ending it; the peephole camera sits
    // on that seat's half (SecondaryRig) and the other seat keeps playing.
    public sealed partial class CampaignInputBridge {
        static readonly FieldInfo DoorFpcField = AccessTools.Field(typeof(Interactable), "firstPersonController");
        static readonly FieldInfo DoorLocalPeepField = AccessTools.Field(typeof(Door), "isLocalPlayerPeeping");
        static readonly MethodInfo DoorLiftMethod = AccessTools.DeclaredMethod(typeof(Door), "GameInput_OnInteractSecondaryLifted");
        static Door peepDoor;
        static FirstPersonController peepActor;
        static bool peepBySecondary, peepLiftRouting, secondPeepHeld;
        static Vector2 peepSavedLook; static bool peepLookSwapped; static float peepStartedAt, peepEndedAt = -1f;

        void BindSeatPeephole(Harmony hooks, BindingFlags flags) {
            int n = 0;
            void Pre(MethodInfo m, string hook, bool post = false) {
                if (m == null) { gateNotes.Add("peephole: missing target for " + hook); return; }
                var h = new HarmonyMethod(typeof(CampaignInputBridge).GetMethod(hook, flags));
                if (post) hooks.Patch(m, postfix: h); else hooks.Patch(m, prefix: h);
                n++;
            }
            Pre(AccessTools.DeclaredMethod(typeof(Door), "SetPeeping", new[] { typeof(bool) }), nameof(DoorSetPeepingPrefix));
            Pre(DoorLiftMethod, nameof(DoorLiftPrefix));
            Pre(AccessTools.DeclaredMethod(typeof(PeepholeCamera), "HandlePeepholeMouseLook"), nameof(PeepLookPrefix));
            Pre(AccessTools.DeclaredMethod(typeof(PeepholeCamera), "HandlePeepholeMouseLook"), nameof(PeepLookPostfix), true);
            Logger.LogInfo("Seat peephole ready (" + n + " hooks).");
        }

        static FirstPersonController ScopeActor() {
            var gm = GameplayManager.Instance;
            if (InSecondaryScope) { var s = SecondaryActor(gm); return s == null ? null : s.GetComponent<FirstPersonController>(); }
            return FindNativePlayer(Unity.Netcode.NetworkManager.Singleton);
        }

        static bool DoorLocallyPeeping(Door d) {
            try { return d != null && DoorLocalPeepField != null && (bool)DoorLocalPeepField.GetValue(d); } catch { return false; }
        }

        internal static bool PeepingActor(FirstPersonController actor) =>
            actor != null && peepActor != null && ReferenceEquals(actor, peepActor) && DoorLocallyPeeping(peepDoor);

        static void DoorSetPeepingPrefix(Door __instance, bool value) {
            if (!SplitView.Present || DoorFpcField == null) return;
            try {
                if (value) {
                    peepDoor = __instance;
                    peepBySecondary = InSecondaryScope;
                    peepActor = ScopeActor();
                    secondPeepHeld = peepBySecondary;
                    peepStartedAt = Time.unscaledTime;
                    self?.Logger.LogInfo("Peephole " + __instance.name + " used by the " + (peepBySecondary ? "second" : "first") + " seat.");
                }
                // Pause, camera move and the way back all go through the door's cached controller: point it at the peeper.
                // Only the peep door is redirected: stock also calls SetPeeping(false) from other door paths (knock,
                // lock...), and a door left cached to the second seat judges the first seat's unlock/open by the
                // other seat's side of the door ("I need to unlock it first" from inside the room).
                if (!ReferenceEquals(__instance, peepDoor) || peepActor == null) return;
                DoorFpcField.SetValue(__instance, peepActor);
                if (!value) peepEndedAt = Time.unscaledTime;
            } catch (Exception ex) { self?.WarnOnce("Peephole seat routing failed: " + ex.Message); }
        }

        // GameInput's release is the first seat's button: it must not end the second seat's peep.
        static bool DoorLiftPrefix(Door __instance) {
            if (!SplitView.Present || peepLiftRouting || !ReferenceEquals(__instance, peepDoor)) return true;
            return !peepBySecondary;
        }

        static void PeepLookPrefix() {
            peepLookSwapped = false;
            if (!SplitView.Present || !peepBySecondary || !DoorLocallyPeeping(peepDoor) || self == null) return;
            peepSavedLook = GameInput.look;
            GameInput.look = self.SecondSeatPeepLook();
            peepLookSwapped = true;
        }
        static void PeepLookPostfix() { if (peepLookSwapped) { GameInput.look = peepSavedLook; peepLookSwapped = false; } }

        Vector2 SecondSeatPeepLook() {
            try {
                var kb = UnityEngine.InputSystem.Keyboard.current;
                bool pad = SecondaryUsesGamepad();
                if (!pad && keyboardSeat != null && keyboardSeat.Value && SecondSeatKeyHeld()) {
                    var role = nativeSeat == CampaignSeat.Marcus ? CampaignSeat.Tessa : CampaignSeat.Marcus;
                    return KeyboardFrame(role).Look * 3f;
                }
                if (other == null) return Vector2.zero;
                var v = other.Player.Look.ReadValue<Vector2>() * GameInput.sensitivity;
                if (pad) v *= Time.deltaTime;
                return v;
            } catch { return Vector2.zero; }
        }

        // Once a peep is over (and its way back has run), the door's cached controller goes back to the native seat,
        // like stock where it always is the local player.
        static void RestorePeepDoorOwner() {
            if (peepDoor == null || peepEndedAt < 0f || DoorLocallyPeeping(peepDoor)) return;
            if (Time.unscaledTime - peepEndedAt < 2f) return;
            try {
                var native = FindNativePlayer(Unity.Netcode.NetworkManager.Singleton);
                if (native != null && DoorFpcField != null) DoorFpcField.SetValue(peepDoor, native);
            } catch { }
            peepDoor = null; peepActor = null; peepBySecondary = false; peepEndedAt = -1f;
        }

        // Second seat: releasing its own secondary interact (RMB / V / Home for the keyboard seat, LB/Talk for a pad seat)
        // ends its peep, like the stock button release.
        void SecondSeatPeepInput() {
            RestorePeepDoorOwner();
            if (!SplitView.Present || !peepBySecondary || peepDoor == null || DoorLiftMethod == null) { secondPeepHeld = false; return; }
            if (!DoorLocallyPeeping(peepDoor)) { secondPeepHeld = false; return; }
            bool held = false;
            try {
                var kb = UnityEngine.InputSystem.Keyboard.current;
                bool pad = SecondaryUsesGamepad();
                if (!pad && kb != null) held = kb[UnityEngine.InputSystem.Key.V].isPressed || kb[UnityEngine.InputSystem.Key.Home].isPressed || kb[UnityEngine.InputSystem.Key.Numpad1].isPressed;
                if (other != null) held |= other.Player.InteractSecondary.IsPressed() || (pad && other.Player.Talk.IsPressed());
            } catch { }
            if (secondPeepHeld && !held) {
                peepLiftRouting = true;
                EnterSecondaryScope();
                try {
                    string view = "";
                    var cam = AccessTools.Field(typeof(Door), "peepholeCamera")?.GetValue(peepDoor) as PeepholeCamera;
                    if (cam != null) view = " view=" + cam.transform.localEulerAngles.ToString("0");
                    DoorLiftMethod.Invoke(peepDoor, null);
                    Logger.LogInfo("Second seat left peephole " + peepDoor.name + " after " + (Time.unscaledTime - peepStartedAt).ToString("0.0") + " s" + view + ".");
                }
                catch (Exception ex) { WarnOnce("Second-seat peephole exit failed: " + (ex.InnerException ?? ex).Message); }
                finally { ExitSecondaryScope(); peepLiftRouting = false; }
            }
            secondPeepHeld = held;
        }
    }
}
