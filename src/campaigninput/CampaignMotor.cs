using System;
using System.Reflection;
using BepInEx.Configuration;
using HarmonyLib;
using Unity.Netcode;
using UnityEngine;
using UnityEngine.InputSystem;

namespace ScratchCreek.LocalCoop {
    public sealed partial class CampaignInputBridge {
        ConfigEntry<bool> motorEnabled, keyboardSeat;
        bool motorAttempted, frameReadWarning;
        internal bool motorKeysFrame;
        Harmony motorHooks;
        void BindMotor() {
            motorEnabled = Config.Bind("CampaignInput", "ExperimentalSecondMotor", false,
                "Route move/look through an existing second locally owned actor only. Does not spawn a character or enable interactions.");
            keyboardSeat = Config.Bind("CampaignInput", "SecondSeatKeyboard", true,
                "Drive the second seat with keys instead of a gamepad: arrows move, . / , turn, PageUp/PageDown look up/down.");
        }
        void ManageMotor() {
            if (!BridgeEnabled || motorEnabled == null || !motorEnabled.Value) { RemoveMotor(); motorAttempted = false; return; }
            if (motorAttempted || native == null || other == null) return;
            motorAttempted = true;
            var hooks = new Harmony("local.scratchcreek.campaigninput.secondmotor");
            try {
                MotorHooks.Install(hooks, this);
                motorHooks = hooks;
                Logger.LogInfo("Second-seat move/look adapter installed; waiting for an eligible actor pair.");
            } catch (Exception ex) {
                try { MotorHooks.Detach(hooks, this); }
                catch (Exception cleanup) { Logger.LogWarning("Second motor cleanup: " + cleanup.Message); }
                Logger.LogWarning("Second motor unavailable: " + ex.Message);
            }
        }
        void RemoveMotor() {
            if (motorHooks == null) return;
            var hooks = motorHooks; motorHooks = null;
            try { MotorHooks.Detach(hooks, this); }
            catch (Exception ex) { Logger.LogWarning("Second motor cleanup: " + ex.Message); }
        }
        internal bool IsEligibleSecondary(FirstPersonController candidate, out CampaignSeat role) {
            role = default;
            bool optedIn = BridgeEnabled && motorEnabled != null && motorEnabled.Value && motorHooks != null;
            if (!optedIn || candidate == null) return false;
            var nm = NetworkManager.Singleton;
            var gm = GameplayManager.Instance;
            var primary = FindNativePlayer(nm);
            if (gm == null || primary == null || primary == candidate) return false;
            var a = gm.marcusTransfrom; var b = gm.tessaTransfrom;
            bool distinct = a != null && b != null && a != b;
            bool primaryMatches = nativeSeat == CampaignSeat.Marcus ? primary.transform == a : primary.transform == b;
            role = nativeSeat == CampaignSeat.Marcus ? CampaignSeat.Tessa : CampaignSeat.Marcus;
            var expected = role == CampaignSeat.Marcus ? a : b;
            bool correct = primaryMatches && primary != candidate && candidate.transform == expected;
            bool spawned = primary.IsSpawned && candidate.IsSpawned && primary.NetworkObjectId != candidate.NetworkObjectId;
            bool owned = spawned && primary.IsOwner && candidate.IsOwner && primary.OwnerClientId == nm.LocalClientId && candidate.OwnerClientId == nm.LocalClientId;
            bool inputs = native != null && GameInput.Instance != null &&
                          primary.playerCamera != null && candidate.playerCamera != null && primary.playerCamera != candidate.playerCamera;
            var first = primary.GetComponent<InteractionHandler>();
            var second = candidate.GetComponent<InteractionHandler>();
            bool callbacks = first != null && second != null && first != second && ReferenceEquals(PrimaryInstance, first);
            bool ok = MotorPolicy.CanRoute(optedIn, true, distinct, correct, spawned, owned, inputs, callbacks, true);
            if (!ok) {
                string why = "d" + B(distinct) + " c" + B(correct) + " s" + B(spawned) + " o" + B(owned) + " i" + B(inputs) + " cb" + B(callbacks);
                if (why != lastEligibility) { lastEligibility = why; Logger.LogInfo("Second seat not routed: " + why + " (" + candidate.name + ")"); }
            } else if (lastEligibility != "ok") { lastEligibility = "ok"; Logger.LogInfo("Second seat routed: " + candidate.name); }
            return ok;
        }
        string lastEligibility;
        static string B(bool v) => v ? "1" : "0";
        // Keyboard seat: per-frame units, because the controller applies rotationY/X += look * lookSpeed
        // (lookSpeed = 2) and the scope multiplies a gamepad frame by 1.5.
        static bool SecondSeatKeyHeld() {
            var kb = UnityEngine.InputSystem.Keyboard.current;
            if (kb == null) return false;
            return kb[UnityEngine.InputSystem.Key.UpArrow].isPressed || kb[UnityEngine.InputSystem.Key.DownArrow].isPressed ||
                   kb[UnityEngine.InputSystem.Key.LeftArrow].isPressed || kb[UnityEngine.InputSystem.Key.RightArrow].isPressed ||
                   kb[UnityEngine.InputSystem.Key.Period].isPressed || kb[UnityEngine.InputSystem.Key.Comma].isPressed ||
                   kb[UnityEngine.InputSystem.Key.PageUp].isPressed || kb[UnityEngine.InputSystem.Key.PageDown].isPressed ||
                   kb[UnityEngine.InputSystem.Key.Numpad8].isPressed || kb[UnityEngine.InputSystem.Key.Numpad2].isPressed ||
                   kb[UnityEngine.InputSystem.Key.Numpad4].isPressed || kb[UnityEngine.InputSystem.Key.Numpad6].isPressed;
        }

        CampaignSeatFrame KeyboardFrame(CampaignSeat role) {
            var kb = UnityEngine.InputSystem.Keyboard.current;
            if (kb == null) return new CampaignSeatFrame(role, CampaignDevice.KeyboardMouse, Vector2.zero, Vector2.zero, false, false);
            float dt = Mathf.Clamp(Time.unscaledDeltaTime, 0.001f, 0.05f);
            bool Held(UnityEngine.InputSystem.Key key) => kb[key].isPressed;
            float moveX = (Held(UnityEngine.InputSystem.Key.RightArrow) ? 1f : 0f) - (Held(UnityEngine.InputSystem.Key.LeftArrow) ? 1f : 0f);
            float moveY = (Held(UnityEngine.InputSystem.Key.UpArrow) ? 1f : 0f) - (Held(UnityEngine.InputSystem.Key.DownArrow) ? 1f : 0f);
            float yaw = ((Held(UnityEngine.InputSystem.Key.Period) || Held(UnityEngine.InputSystem.Key.Numpad6)) ? 1f : 0f) -
                        ((Held(UnityEngine.InputSystem.Key.Comma) || Held(UnityEngine.InputSystem.Key.Numpad4)) ? 1f : 0f);
            float pitch = ((Held(UnityEngine.InputSystem.Key.PageUp) || Held(UnityEngine.InputSystem.Key.Numpad8)) ? 1f : 0f) -
                          ((Held(UnityEngine.InputSystem.Key.PageDown) || Held(UnityEngine.InputSystem.Key.Numpad2)) ? 1f : 0f);
            const float turnDegreesPerSecond = 120f, pitchDegreesPerSecond = 90f, unit = 1f / 3f;
            var look = new Vector2(yaw * turnDegreesPerSecond * dt * unit, pitch * pitchDegreesPerSecond * dt * unit);
            return new CampaignSeatFrame(role, CampaignDevice.Gamepad, new Vector2(moveX, moveY), look, false, false);
        }

        // Second seat sprint, same semantics as stock GameInput: keyboard = hold, gamepad = toggle on press.
        bool otherPadSprint;
        internal bool OtherSeatSprint(CampaignDevice device) {
            if (other == null || SplitView.Suspended) return false;
            try {
                var a = other.Player.Sprint;
                if (device == CampaignDevice.Gamepad) {
                    if (a.WasPressedThisFrame()) otherPadSprint = !otherPadSprint;
                    return otherPadSprint;
                }
                return a.IsPressed();
            } catch { return false; }
        }

        internal bool MotorFrame(FirstPersonController actor, out CampaignSeatFrame frame) {
            frame = default;
            if (!IsEligibleSecondary(actor, out var role)) return false;
            // A paused actor or a scripted camera means the stock scene owns the moment. Keep the
            // clone neutral instead of letting it inherit Marcus's keys.
            if (SplitView.Suspended) {
                frame = new CampaignSeatFrame(role, CampaignDevice.KeyboardMouse, Vector2.zero, Vector2.zero, false, false);
                return true;
            }
            // Keys only take over while they are actually held, so a gamepad friend and a keyboard
            // friend can share the seat without one source silently disabling the other.
            bool keys = keyboardSeat != null && keyboardSeat.Value && SecondSeatKeyHeld();
            bool padReady = !HoltekSelected || SelectedPad() != null;
            var device = role == activeGamepadSeat && padReady && !keys ? CampaignDevice.Gamepad : CampaignDevice.KeyboardMouse;
            // Once the opted-in pair is known, a missing/pending input source is neutral, not Marcus's input.
            frame = new CampaignSeatFrame(role, device, Vector2.zero, Vector2.zero, false, false);
            motorKeysFrame = false;
            // A seated passenger may still look around (stock co-op allows it), but must not walk.
            bool seated = actor.GetCurrentSeat() != null;
            bool walking = !actor.IsPlayerPaused() && Application.isFocused && (keys || padReady);
            if (walking && keys) {
                motorKeysFrame = true;
                var typed = KeyboardFrame(role);
                frame = seated ? new CampaignSeatFrame(role, typed.Device, Vector2.zero, typed.Look, false, false) : typed;
                return true;
            }
            if (walking) {
                try {
                    if (ReadOtherSeat(true, out var next) && next.Seat == role && next.Device == device)
                        frame = seated ? new CampaignSeatFrame(role, next.Device, Vector2.zero, next.Look, next.InteractPressed, next.JumpPressed) : next;
                    frameReadWarning = false;
                } catch (Exception ex) {
                    if (!frameReadWarning) Logger.LogWarning("Secondary input read failed; using neutral: " + ex.Message);
                    frameReadWarning = true;
                }
            }
            return true;
        }
    }

    // Steam build (v24065593): GameInput is one global object whose per-frame state lives in static
    // fields (move/look/focus/sprint) and whose buttons are static ActionEX events. The secondary
    // actor therefore runs its stock Update with those statics temporarily swapped for its own seat
    // frame, and the shared button events are filtered per actor.
    internal static class MotorHooks {
        static CampaignInputBridge bridge;
        static int depth;
        static bool secondaryFrame;

        static MethodInfo Require(Type t, string name, Type returns, Type[] args) {
            var method = AccessTools.DeclaredMethod(t, name, args);
            if (method == null || method.IsStatic || method.ReturnType != returns)
                throw new MissingMethodException(t.FullName, name);
            return method;
        }
        static HarmonyMethod Hook(string name) => new HarmonyMethod(typeof(MotorHooks).GetMethod(name, BindingFlags.Static | BindingFlags.NonPublic));
        internal static void Install(Harmony h, CampaignInputBridge b) {
            var update = Require(typeof(FirstPersonController), "Update", typeof(void), Type.EmptyTypes);
            var sprint = Require(typeof(GameInput), "IsSprinting", typeof(bool), Type.EmptyTypes);
            var jump = Require(typeof(FirstPersonController), "GameInput_OnJump", typeof(void), Type.EmptyTypes);
            var crouch = Require(typeof(FirstPersonController), "GameInput_OnCrouch", typeof(void), Type.EmptyTypes);
            var events = new[] { "GameInput_OnInteract", "GameInput_OnInteractLifted", "GameInput_OnInteractSecondary",
                "GameInput_OnInteractSecondaryLifted", "GameInput_OnThrow" };
            var handlers = new MethodInfo[events.Length];
            for (int i = 0; i < events.Length; i++) handlers[i] = Require(typeof(InteractionHandler), events[i], typeof(void), Type.EmptyTypes);
            h.Patch(update, prefix: Hook(nameof(ScopeEnter)), finalizer: Hook(nameof(ScopeExit)));
            h.Patch(sprint, prefix: Hook(nameof(SprintInput)));
            h.Patch(jump, prefix: Hook(nameof(ControllerEvent)));
            h.Patch(crouch, prefix: Hook(nameof(ControllerEvent)));
            foreach (var handler in handlers) h.Patch(handler, prefix: Hook(nameof(InteractionEvent)));
            var onInput = AccessTools.DeclaredMethod(typeof(GameInput), "OnInputEvent");
            if (onInput != null) h.Patch(onInput, prefix: Hook(nameof(InputEventPrefix)));
            bridge = b;
        }
        internal static void Detach(Harmony h, CampaignInputBridge b) {
            if (bridge == b) bridge = null;
            h.UnpatchSelf();
        }

        struct Saved {
            internal bool Active, Tessa;
            internal Vector2 Move, Look;
            internal float Focus;
            internal bool Sprint;
        }

        static void ScopeEnter(FirstPersonController __instance, out Saved __state) {
            __state = default;
            if (bridge == null || depth > 0 || !bridge.MotorFrame(__instance, out var frame)) return;
            __state.Active = true;
            __state.Move = GameInput.move; __state.Look = GameInput.look; __state.Focus = GameInput.focus; __state.Sprint = GameInput.sprint;
            Vector2 look;
            if (bridge.motorKeysFrame) look = frame.Look * 1.5f;
            else if (frame.Device == CampaignDevice.Gamepad) look = frame.Look * GameInput.sensitivity * Time.deltaTime;
            else look = frame.Look * GameInput.sensitivity;
            secondSprint = !bridge.motorKeysFrame && bridge.OtherSeatSprint(frame.Device);
            GameInput.move = frame.Move; GameInput.look = look; GameInput.focus = 0f; GameInput.sprint = secondSprint;
            depth++; secondaryFrame = true;
            CampaignInputBridge.EnterSecondaryScope();
            __state.Tessa = true;
        }
        static void ScopeExit(Saved __state) {
            if (!__state.Active) return;
            if (__state.Tessa) CampaignInputBridge.ExitSecondaryScope();
            GameInput.move = __state.Move; GameInput.look = __state.Look; GameInput.focus = __state.Focus; GameInput.sprint = __state.Sprint;
            depth--; secondaryFrame = depth > 0;
        }
        static bool secondSprint;
        static bool SprintInput(ref bool __result) { if (!secondaryFrame) return true; __result = secondSprint; return false; }
        // The shared stock jump/crouch events must not move the second actor; the second seat's own buttons call the
        // same handlers directly (DirectController) and are let through.
        internal static bool directController;
        static bool ControllerEvent(FirstPersonController __instance) => directController || bridge == null || !bridge.IsEligibleSecondary(__instance, out _);
        static bool InteractionEvent(InteractionHandler __instance) => bridge == null || !bridge.IsEligibleSecondary(__instance.GetComponent<FirstPersonController>(), out _);
        // The stock game zeroes look input from any device that is not "current" and switches the current
        // device on any activity. With two seats that made the second player's pad steal the first
        // player's mouse. Only the native seat's own devices may change the current device.
        static bool InputEventPrefix(InputDevice device) => bridge == null || bridge.NativeSeatOwns(device);
    }
}
