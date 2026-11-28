using System;
using System.Collections;
using System.Reflection;
using BepInEx.Configuration;
using HarmonyLib;
using Unity.Netcode;
using UnityEngine;

namespace ScratchCreek.LocalCoop {
    // Second-seat actions. The game has one prompt UI and one InteractionHandler.Instance, and its
    // interactable ray is hardcoded to the screen centre, which is the wrong place for a half-screen
    // viewport. This module gives the secondary actor its own ray, its own prompt line and its own keys.
    public sealed partial class CampaignInputBridge {
        static string lastSecondTargetLog; static float lastSecondTargetAt;
        const BindingFlags SeatPrivate = BindingFlags.Instance | BindingFlags.NonPublic;
        static readonly FieldInfo CameraField = typeof(InteractionHandler).GetField("playerCamera", SeatPrivate);
        static readonly FieldInfo MaskField = typeof(InteractionHandler).GetField("raycastLayerMask", SeatPrivate);
        static readonly FieldInfo RayField = typeof(InteractionHandler).GetField("ray", SeatPrivate);
        static readonly FieldInfo SelectedField = typeof(InteractionHandler).GetField("selectedInteractable", SeatPrivate);
        static readonly FieldInfo SeatField = typeof(FirstPersonController).GetField("currentSeat", SeatPrivate);
        static readonly MethodInfo SeatGetUpMethod = AccessTools.DeclaredMethod(typeof(InteractableSeat), "SeatGetUp");
        static readonly FieldInfo PromptTextField = typeof(Interactable).GetField("selectedContorlsText", SeatPrivate);
        static readonly MethodInfo SetSelectedMethod = typeof(InteractionHandler).GetMethod("SetSelectedInteractable", SeatPrivate);
        ConfigEntry<bool> secondActions;
        Harmony actionHooks;
        string secondPrompt, promptWarning;
        static GUIStyle promptStyle;
        static readonly MethodInfo ControllerJumpMethod = AccessTools.DeclaredMethod(typeof(FirstPersonController), "GameInput_OnJump", Type.EmptyTypes);
        static readonly MethodInfo ControllerCrouchMethod = AccessTools.DeclaredMethod(typeof(FirstPersonController), "GameInput_OnCrouch", Type.EmptyTypes);
        // Jump/crouch of the second seat: the stock handlers on its own actor, past the filter that keeps the shared
        // stock events (the first seat's buttons) away from it.
        static void DirectController(MethodInfo method, FirstPersonController actor) {
            if (method == null || actor == null) return;
            MotorHooks.directController = true;
            try { method.Invoke(actor, null); } finally { MotorHooks.directController = false; }
        }

        static readonly Type FtfNetworkType = typeof(GameplayManager).Assembly.GetType("FTF.Netcode.Network");
        static PlayerData secondaryRecord;
        static int secondaryDepth;
        // The whole game asks Network.GetPlayerData().survivor, which always answers with the native
        // client's survivor because a single local client is connected. While the secondary actor's own
        // code runs, answer with the secondary survivor (whichever character that seat picked).
        internal static bool InSecondaryScope => secondaryDepth > 0;
        // Enter/Exit are strictly paired (try/finally at every call site). Besides the survivor identity the
        // scope points the stock "local player" statics at the secondary actor (see CampaignIdentityScope.cs).
        internal static void EnterSecondaryScope() { secondaryDepth++; secondaryFrames.Push(OpenSecondaryFrame()); }
        internal static void ExitSecondaryScope() {
            if (secondaryDepth > 0) secondaryDepth--;
            if (secondaryFrames.Count > 0) CloseSecondaryFrame(secondaryFrames.Pop());
        }
        static bool GetPlayerDataPrefix(ref PlayerData __result) {
            if (secondaryDepth <= 0 || !IsPlayableSurvivor(secondaryRecord.survivor)) return true;
            __result = secondaryRecord;
            return false;
        }
        // The secondary seat plays the survivor the native client did NOT pick. Derived in exactly one
        // place (here); every other module reads secondaryRecord / SecondaryActor.
        void CacheSecondaryRecord() {
            var nm = NetworkManager.Singleton;
            if (nm == null || !nm.IsListening || FtfNetworkType == null) return;
            var data = CallLocalPlayerData(nm);
            var wanted = OppositeSurvivor(data.survivor);
            if (!IsPlayableSurvivor(wanted) || secondaryRecord.survivor == wanted) return;
            var previous = secondaryRecord.survivor;
            data.clientID = SyntheticClientId;
            data.survivor = wanted;
            data.name = SurvivorLabel(wanted);
            secondaryRecord = data;
            Logger.LogInfo(IsPlayableSurvivor(previous)
                ? "Secondary survivor changed " + previous + " -> " + wanted + " (native client is " + OppositeSurvivor(wanted) + ")."
                : "Secondary survivor context cached as " + wanted + " (synthetic client " + SyntheticClientId + ", native client is " + OppositeSurvivor(wanted) + ").");
        }
        static PlayerData CallLocalPlayerData(NetworkManager nm) {
            // Steam build: the native local client is always the lobby host (hostData). GetHost is not
            // hooked, so this is the real record even inside a secondary scope or setup pass.
            try { return PlayerData.GetHost(); }
            catch { return default; }
        }

        // Each step of a Tessa-started coroutine runs inside her identity scope; the gap between
        // steps stays neutral so Marcus's own Update is unaffected.
        static bool StartScopedCoroutine(ref IEnumerator __0) {
            if (secondaryDepth > 0 && __0 != null) __0 = SecondaryScoped(__0);
            return true;
        }

        static IEnumerator SecondaryScoped(IEnumerator inner) {
            while (true) {
                EnterSecondaryScope();
                bool more;
                object current;
                try { more = inner.MoveNext(); current = more ? inner.Current : null; }
                finally { ExitSecondaryScope(); }
                if (!more) yield break;
                // A yielded IEnumerator (e.g. `yield return base.SeatInteracted(h)`) is run by the engine as a nested
                // routine, not through StartCoroutine, so it would escape the scope; scope it too.
                if (current is IEnumerator nested) current = SecondaryScoped(nested);
                yield return current;
            }
        }

        void BindSecondSeat() {
            secondActions = Config.Bind("CampaignInput", "SecondSeatActions", true,
                "Second seat interacts with Insert, drops with Delete, talks with Home, and shows its own prompt.");
            try {
                actionHooks = new Harmony("local.scratchcreek.campaigninput.secondactions");
                var flags = BindingFlags.Static | BindingFlags.NonPublic;
                actionHooks.Patch(AccessTools.DeclaredMethod(typeof(InteractionHandler), "HandleInteractable", new[] { typeof(bool) }),
                    prefix: new HarmonyMethod(typeof(CampaignInputBridge).GetMethod(nameof(InteractionPrefix), flags)));
                actionHooks.Patch(AccessTools.DeclaredMethod(typeof(Interactable), "Selected", new[] { typeof(InteractionHandler) }),
                    prefix: new HarmonyMethod(typeof(CampaignInputBridge).GetMethod(nameof(SelectedPrefix), flags)));
                actionHooks.Patch(AccessTools.DeclaredMethod(typeof(Interactable), "DeSelected", new[] { typeof(InteractionHandler) }),
                    prefix: new HarmonyMethod(typeof(CampaignInputBridge).GetMethod(nameof(DeselectedPrefix), flags)));
                BindSelectOverrides(actionHooks, flags);
                var localData = AccessTools.DeclaredMethod(typeof(PlayerData), "GetLocal", Type.EmptyTypes);
                if (localData != null)
                    actionHooks.Patch(localData, prefix: new HarmonyMethod(typeof(CampaignInputBridge).GetMethod(nameof(GetPlayerDataPrefix), flags)));
                else Logger.LogWarning("PlayerData.GetLocal missing; second seat keeps the native identity.");
                // Engine coroutines escape the synchronous action scope. Wrap any routine started
                // from Tessa's context so every step still identifies as Tessa (seats, bathtub,
                // dialogue sequences), without touching routines started by Marcus.
                actionHooks.Patch(AccessTools.DeclaredMethod(typeof(MonoBehaviour), "StartCoroutine", new[] { typeof(IEnumerator) }),
                    prefix: new HarmonyMethod(typeof(CampaignInputBridge).GetMethod(nameof(StartScopedCoroutine), flags)));
                BindSeatIdentity(actionHooks, flags);
                BindItemPickup(actionHooks, flags);
                BindControlsScheme(actionHooks, flags);
                Logger.LogInfo("Second-seat actions ready: E interact, G drop, V talk (Insert/Delete/Home kept as alternates).");
            } catch (Exception ex) {
                Logger.LogWarning("Second-seat prompt isolation unavailable: " + ex.Message);
                actionHooks = null;
            }
        }

        static bool IsSecondaryHandler(InteractionHandler handler) {
            if (self == null || handler == null) return false;
            return self.IsEligibleSecondary(handler.GetComponent<FirstPersonController>(), out _);
        }

        // Stock ray uses Screen.width/2, Screen.height/2 - the centre of the whole window, which is the
        // left edge of the secondary viewport. Use the centre of this actor's own viewport instead.
        static bool InteractionPrefix(InteractionHandler __instance, bool __0) {
            if (IsSecondaryHandler(__instance)) {
                try { PickForSecondary(__instance, __0); } catch (Exception ex) { self?.WarnOnce("Secondary ray failed: " + ex.Message); }
                return false;
            }
            if (SplitView.Active && IsPrimaryHandler(__instance)) {
                try { PickForPrimary(__instance, __0); } catch (Exception ex) { self?.WarnOnce("Primary viewport ray failed: " + ex.Message); }
                return false;
            }
            return true;
        }

        static void PickForSecondary(InteractionHandler handler, bool bypass) {
            var camera = CameraField == null ? null : CameraField.GetValue(handler) as Camera;
            if (camera == null) return;
            // While seated the stock seat stays the focused target even when the camera looks away,
            // because that is the only object that can stand the player up again.
            var seatOwner = handler.firstPersonController;
            var seat = seatOwner != null && seatOwner.IsPlayerSitting() && SeatField != null ? SeatField.GetValue(seatOwner) as Interactable : null;
            if (seat != null) {
                // Stock still focuses "usable while sitting" objects the sitter looks at (the car door from inside,
                // the radio): without that the keyboard seat could not open its door and stayed locked in the car.
                Interactable pick = seat;
                var sitRay = camera.ViewportPointToRay(new Vector3(0.5f, 0.5f, 0f));
                var sitMask = MaskField == null ? (LayerMask)(-1) : (LayerMask)MaskField.GetValue(handler);
                if (Physics.Raycast(sitRay, out var sitHit, float.PositiveInfinity, sitMask, QueryTriggerInteraction.Ignore)
                    && sitHit.collider.transform.TryGetComponent<Interactable>(out var sitCand) && sitCand != null && sitCand != seat
                    && sitCand.interactableWhileSitting
                    && Vector3.Distance(sitHit.collider.transform.position, handler.transform.position) < sitCand.interactableDistance) {
                    if (RayField != null) RayField.SetValue(handler, sitRay);
                    pick = sitCand;
                }
                var seated = SelectedField == null ? null : SelectedField.GetValue(handler) as Interactable;
                if (seated != pick) SetSelectedMethod?.Invoke(handler, new object[] { pick });
                return;
            }
            var ray = camera.ViewportPointToRay(new Vector3(0.5f, 0.5f, 0f));
            if (RayField != null) RayField.SetValue(handler, ray);
            var mask = MaskField == null ? (LayerMask)(-1) : (LayerMask)MaskField.GetValue(handler);
            var controller = handler.firstPersonController;
            Interactable chosen = null;
            if (Physics.Raycast(ray, out var hit, float.PositiveInfinity, mask, QueryTriggerInteraction.Ignore)) {
                hit.collider.transform.TryGetComponent<Interactable>(out var candidate); // same lookup as stock HandleInteractable
                bool near = candidate != null && Vector3.Distance(hit.collider.transform.position, handler.transform.position) < candidate.interactableDistance;
                bool sitting = controller != null && controller.IsPlayerSitting() && candidate != null && !candidate.interactableWhileSitting;
                // Stock leaves the current selection untouched in this case (no else branch); clearing it
                // here dropped the seat prompt while the sitter looked at a non-sitting interactable.
                if (near && sitting) return;
                if (near) chosen = candidate;
            }
            var current = SelectedField == null ? null : SelectedField.GetValue(handler) as Interactable;
            if (chosen == null && current == null) return;
            if (chosen == current && !bypass) return;
            SetSelectedMethod?.Invoke(handler, new object[] { chosen });
            if (chosen != null && self != null && (chosen.name != lastSecondTargetLog || Time.unscaledTime - lastSecondTargetAt > 3f)) {
                if (Verbose && Time.unscaledTime - lastSecondTargetAt > 1f) self.Logger.LogInfo("Tessa target: " + chosen.name + " (" + chosen.GetType().Name + ").");
                lastSecondTargetLog = chosen.name; lastSecondTargetAt = Time.unscaledTime;
            }
        }

        // Keeping the secondary focus out of UIManager prevents both halves fighting over one prompt text.
        static bool SelectedPrefix(InteractionHandler __0) { return !IsSecondaryHandler(__0); }
        static bool DeselectedPrefix(InteractionHandler __0) { return !IsSecondaryHandler(__0); }

        void WarnOnce(string message) {
            if (promptWarning == message) return;
            promptWarning = message;
            Logger.LogWarning(message);
        }

        bool tessaInteractHeld, padInteractHeld;
        static bool actionErrorLogged;

        void ManageSecondSeat() {
            if (secondActions == null || !secondActions.Value) { secondPrompt = null; SetTessaPrompt(null, false); return; }
            SecondSeatPauseInput();
            SecondSeatPeepInput();
            var nm = NetworkManager.Singleton;
            var gm = GameplayManager.Instance;
            var primary = gm == null ? null : FindNativePlayer(nm);
            if (primary == null) { secondPrompt = null; SetTessaPrompt(null, false); return; }
            var other = gm.tessaTransfrom != null && gm.tessaTransfrom != primary.transform ? gm.tessaTransfrom : gm.marcusTransfrom;
            if (other == null || other == primary.transform) { secondPrompt = null; SetTessaPrompt(null, false); return; }
            secondaryTransform = other;
            var handler = other.GetComponent<InteractionHandler>();
            var keyboard = UnityEngine.InputSystem.Keyboard.current;
            if (handler == null || keyboard == null || !handler.enabled) { secondPrompt = null; SetTessaPrompt(null, false); return; }
            CacheSecondaryRecord();
            try {
                EnterSecondaryScope();
                try {
                    // The keyboard seat uses the same keys the stock game shows for a keyboard player.
                    // Interact comes from the seat's own copy of the stock action map, so the left mouse
                    // button the prompt shows (and any rebinding) works exactly like for a solo player.
                    if (SecondSeatBookInput(keyboard)) goto SeatKeysDone;
                    bool keyboardSeat = !SecondaryUsesGamepad();
                    bool interactHeld = keyboard[UnityEngine.InputSystem.Key.E].isPressed ||
                                        keyboard[UnityEngine.InputSystem.Key.Insert].isPressed ||
                                        keyboard[UnityEngine.InputSystem.Key.Numpad0].isPressed ||
                                        (keyboardSeat && this.other != null && this.other.Player.Interact.IsPressed());
                    var keyboardSitting = handler.firstPersonController != null && handler.firstPersonController.IsPlayerSitting();
                    if (interactHeld && !tessaInteractHeld) {
                        // Sitting: E works on what the seat looks at (a car door, the radio - stock lets the keyboard
                        // player open the door from inside); only with nothing else in sight it stands up as before.
                        if (keyboardSitting) {
                            var sitTarget = handler.GetSelectedInteractable();
                            if (sitTarget != null && !(sitTarget is InteractableSeat)) Act(handler, false);
                            else SeatAction(handler);
                        }
                        else Act(handler, false);
                    } else if (!interactHeld && tessaInteractHeld) Lift(handler);
                    tessaInteractHeld = interactHeld;
                    if (Pressed(keyboard, UnityEngine.InputSystem.Key.G, UnityEngine.InputSystem.Key.Delete) ||
                        Pressed(keyboard, UnityEngine.InputSystem.Key.Numpad5, UnityEngine.InputSystem.Key.Numpad5)) handler.ThrowItem();
                    // Secondary interact (knock, etc.) also comes from the seat's own copy of the stock map: right mouse
                    // button for a keyboard seat, exactly the key the stock prompt shows.
                    if (Pressed(keyboard, UnityEngine.InputSystem.Key.V, UnityEngine.InputSystem.Key.Home) ||
                        Pressed(keyboard, UnityEngine.InputSystem.Key.Numpad1, UnityEngine.InputSystem.Key.Numpad1) ||
                        (keyboardSeat && this.other != null && this.other.Player.InteractSecondary.WasPressedThisFrame())) Act(handler, true);
                    // The seat prompt says Space, so Space must stand the keyboard seat up exactly like the
                    // stock keyboard player; anywhere else it is the ordinary jump.
                    if (Pressed(keyboard, UnityEngine.InputSystem.Key.Space, UnityEngine.InputSystem.Key.Space)) {
                        if (keyboardSitting) SeatAction(handler);
                        else DirectController(ControllerJumpMethod, handler.firstPersonController);
                    }
                    // Crouch: the seat's own copy of the stock map (keyboard C, like the stock keyboard player).
                    if (keyboardSeat && this.other != null && this.other.Player.Crouch.WasPressedThisFrame() && !keyboardSitting)
                        DirectController(ControllerCrouchMethod, handler.firstPersonController);
                    if (keyboard[UnityEngine.InputSystem.Key.F].wasPressedThisFrame && !HeardSkipOwnsTalkKey && !TrySecondSeatTalkToStart()) TalkToNpc(handler);
                    // Flashlight: the seat's own copy of the stock binding (keyboard F / pad right stick), its own light only.
                    if (this.other != null && this.other.Player.Flashlight.WasPressedThisFrame()) SecondSeatFlashlight(handler);
                    // The seat's own copy of the stock map carries its Phone binding (keyboard Tab / pad button).
                    if (this.other != null && this.other.Player.Phone.WasPressedThisFrame()) SecondSeatPhonePressed();
                    // Door lock (keyboard L / pad D-pad down) from the same copy of the stock map.
                    if (this.other != null && this.other.Player.DoorLock.WasPressedThisFrame()) SecondSeatDoorLock(handler);
                    // Only the seat that owns the pad reads pad actions; the keyboard seat drives the
                    // same actions from its own keys, otherwise one press would fire twice.
                    if (other != null && gamepad != null && SecondaryUsesGamepad()) PadActions(handler);
                    SeatKeysDone: ;
                } finally { ExitSecondaryScope(); }
                UpdateTessaPrompt(handler);
            } catch (Exception ex) {
                if (!actionErrorLogged) { actionErrorLogged = true; WarnOnce("Second-seat action failed: " + ex); }
            }
        }

        // Stock toggles a lock only on the door the local player has selected (Interactable.selected). The second
        // seat's selection is kept out of the stock selection path, so mark its door selected for the toggle only.
        static readonly MethodInfo DoorLockToggleMethod = AccessTools.Method(typeof(Door), "OnDoorLockToggle");
        static readonly FieldInfo InteractableSelectedField = AccessTools.Field(typeof(Interactable), "selected");
        static void SecondSeatDoorLock(InteractionHandler handler) {
            var door = handler == null ? null : handler.GetSelectedInteractable() as Door;
            if (door == null || DoorLockToggleMethod == null || InteractableSelectedField == null) return;
            bool was = false;
            // Stock OnDoorLockToggle writes the new lock line through SetContorlsString; in this scope that lands in
            // secondaryControls, which would then pin that line over every later target. The per-frame door prompt
            // already follows the lock state, so keep whatever secondaryControls held before.
            var savedControls = secondaryControls;
            try {
                was = (bool)InteractableSelectedField.GetValue(door);
                InteractableSelectedField.SetValue(door, true);
                DoorLockToggleMethod.Invoke(door, null);
                self?.Logger.LogInfo("Second-seat lock toggle on " + door.name + ".");
            } catch (Exception ex) { self?.WarnOnce("Second-seat door lock failed: " + (ex.InnerException ?? ex).Message); }
            finally { try { InteractableSelectedField.SetValue(door, was); } catch { } secondaryControls = savedControls; }
        }

        static bool Pressed(UnityEngine.InputSystem.Keyboard keyboard, UnityEngine.InputSystem.Key primary, UnityEngine.InputSystem.Key alternate) =>
            keyboard[primary].wasPressedThisFrame || keyboard[alternate].wasPressedThisFrame;

        // Stock sends DeInteracted when the interact button is released; holding keeps multi-grab
        // items attached, releasing lets go exactly like a single-player keyboard player.
        static void Lift(InteractionHandler handler) {
            var target = handler.GetSelectedInteractable();
            if (target != null) target.DeInteracted(handler);
            var item = CurrentItemField == null ? null : CurrentItemField.GetValue(handler) as BaseItem;
            if (item != null) item.DeInteracted(handler);
        }

        // Gamepad buttons come from the filtered secondary action map, exactly the same actions
        // and bindings the stock game uses. Holding Interact keeps a multi-grab item attached.
        void PadActions(InteractionHandler handler) {
            var player = other.Player;
            bool held = player.Interact.IsPressed();
            if (held && !padInteractHeld) Act(handler, false);
            else if (!held && padInteractHeld) Lift(handler);
            padInteractHeld = held;
            if (player.Throw.WasPressedThisFrame()) handler.ThrowItem();
            // Stock pad secondary interact is LB (the prompt shows it); Talk stays as an alternate.
            if (player.Talk.WasPressedThisFrame() || player.InteractSecondary.WasPressedThisFrame()) Act(handler, true);
            if (player.Crouch.WasPressedThisFrame() && handler.firstPersonController != null && !handler.firstPersonController.IsPlayerSitting())
                DirectController(ControllerCrouchMethod, handler.firstPersonController);
            if (player.Jump.WasPressedThisFrame()) {
                if (handler.firstPersonController != null && handler.firstPersonController.IsPlayerSitting()) SeatAction(handler);
                else DirectController(ControllerJumpMethod, handler.firstPersonController);
            }
        }

        // Conversations are started by the stock NPC entry point, not by the generic item path, so the
        // second seat can talk to every NPC the primary seat can.
        // Seats are the only way in and out of the sitting state, so the second seat talks to the seat
        // object itself instead of relying on its ray happening to point at the chair.
        static float lastSeatGetUpAt = -10f;
        static void SeatAction(InteractionHandler handler) {
            var controller = handler.firstPersonController;
            var seat = SeatField == null || controller == null ? null : SeatField.GetValue(controller) as InteractableSeat;
            // Stock stands a player up through the seat's own get-up routine, which fades the screen and
            // re-enables the character controller; calling the sit path again would simply do nothing.
            if (seat != null && controller.IsPlayerSitting() && SeatGetUpMethod != null) {
                // Stock starts the get-up once (SeatGetUpCoroutine guard); a second press during the 0.4 s fade must not
                // start a second routine on a seat that has just been released.
                if (Time.unscaledTime - lastSeatGetUpAt < 0.9f) return;
                lastSeatGetUpAt = Time.unscaledTime;
                self?.Logger.LogInfo("Second-seat standing up from " + seat.name + ".");
                seat.StartCoroutine((IEnumerator)SeatGetUpMethod.Invoke(seat, null));
                return;
            }
            Act(handler, false);
        }

        static void TalkToNpc(InteractionHandler handler) {
            var target = handler == null ? null : handler.GetSelectedInteractable();
            var npc = target as NPCBase;
            if (npc == null) { if (target != null) Act(handler, false); return; }
            try {
                self?.Logger.LogInfo("Second-seat dialogue with " + npc.name + ".");
                npc.StartConvoRpc(false, true);
            } catch (Exception ex) { self?.WarnOnce("Second-seat dialogue failed: " + ex.Message); }
        }

        static void Act(InteractionHandler handler, bool secondary) {
            if (!secondary && TrySecondSeatOptionClick()) return;
            var target = handler.GetSelectedInteractable();
            if (target == null) { self?.WarnOnce("Second-seat action had no target."); return; }
            if (target.IsBypassCrosshair()) {
                self?.WarnOnce("Second-seat action target bypasses crosshair: " + target.name + ".");
                if (!(target is MultiGrabItem) && !(target is MultiGrabItemGrabber)) return;
            }
            if (self != null) self.Logger.LogInfo("Second-seat " + (secondary ? "secondary" : "interact") + " on " + target.name + ".");
            if (!secondary && target is BaseItem item && !handler.IsHolding()) { ForcePickup(handler, item); return; }
            if (secondary) target.InteractedSecondary(handler);
            else target.Interacted(handler);
        }

        static string Describe(InteractionHandler handler) {
            if (handler.IsHolding()) return ModText("[G] бросить", "[G] Throw");
            var target = handler.GetSelectedInteractable();
            if (target == null) return null;
            return Localized(PromptTextField == null ? null : PromptTextField.GetValue(target)) ?? ModText("[E] взаимодействовать", "[E] Interact");
        }

        static string Localized(object value) {
            if (value == null) return null;
            try {
                var method = value.GetType().GetMethod("GetLocalizedString", Type.EmptyTypes);
                var text = method == null ? value.ToString() : method.Invoke(value, null) as string;
                return string.IsNullOrEmpty(text) ? null : text;
            } catch { return null; }
        }

        void DrawSecondPrompt() {
            if (!SplitView.Active || promptRoot != null || string.IsNullOrEmpty(secondPrompt)) return;
            if (promptStyle == null) {
                promptStyle = new GUIStyle(GUI.skin.label);
                promptStyle.alignment = TextAnchor.MiddleCenter;
                promptStyle.fontSize = 18;
                promptStyle.wordWrap = true;
                promptStyle.normal.textColor = Color.white;
            }
            var rect = new Rect(Screen.width * 0.5f + 24f, Screen.height - 128f, Screen.width * 0.5f - 48f, 32f);
            var old = GUI.color;
            GUI.color = new Color(0f, 0f, 0f, 0.55f);
            GUI.Box(rect, GUIContent.none);
            GUI.color = old;
            GUI.Label(rect, secondPrompt, promptStyle);
        }

        // The stock crosshair is a single shared object; the secondary view gets its own dot so
        // both players can see where they aim. It brightens while the secondary actor has a usable target.
        void DrawSecondCrosshair() {
            if (!SplitView.Active || crossRoot != null) return; // the HUD clone is her crosshair; the dot is only the fallback
            var gm = GameplayManager.Instance;
            var actor = SecondaryActor(gm);
            var handler = actor == null ? null : actor.GetComponent<InteractionHandler>();
            if (handler == null || !handler.enabled) return;
            var old = GUI.color;
            GUI.color = handler.GetSelectedInteractable() != null ? Color.white : new Color(1f, 1f, 1f, 0.6f);
            GUI.DrawTexture(new Rect(Screen.width * 0.75f - 1f, Screen.height * 0.5f - 1f, 3f, 3f), Texture2D.whiteTexture);
            GUI.color = old;
        }
    }
}
