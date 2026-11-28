using System;
using System.Collections.Generic;
using System.Reflection;
using BepInEx;
using BepInEx.Configuration;
using SeatRouting;
using Unity.Netcode;
using Unity.Netcode.Transports.UTP;
using UnityEngine;
using UnityEngine.InputSystem;
using UnityEngine.InputSystem.Utilities;

namespace ScratchCreek.LocalCoop {
    public enum CampaignSeat { Marcus, Tessa }
    public enum CampaignDevice { KeyboardMouse, Gamepad }
    public readonly struct CampaignSeatFrame {
        public readonly CampaignSeat Seat;
        public readonly CampaignDevice Device;
        public readonly Vector2 Move, Look;
        public readonly bool InteractPressed, JumpPressed;
        internal CampaignSeatFrame(CampaignSeat seat, CampaignDevice device, Vector2 move, Vector2 look, bool interact, bool jump) {
            Seat = seat; Device = device; Move = move; Look = look; InteractPressed = interact; JumpPressed = jump;
        }
    }

    [BepInPlugin("local.scratchcreek.campaigninput", "Scratch Creek Campaign Input Bridge", "1.0.0")]
    public sealed partial class CampaignInputBridge : BaseUnityPlugin {
        const BindingFlags PrivateInstance = BindingFlags.Instance | BindingFlags.NonPublic;
        static readonly FieldInfo ActionField = typeof(GameInput).GetField("input", BindingFlags.Instance | BindingFlags.Public);
        static CampaignInputBridge self;
        ConfigEntry<bool> armed;
        ConfigEntry<bool> verboseLog;
        internal static bool Verbose => self != null && self.verboseLog != null && self.verboseLog.Value;
        ConfigEntry<CampaignSeat> gamepadCharacter;
        PlayerInputActions native, other, blocked;
        ReadOnlyArray<InputDevice>? previous;
        InputDevice[] written, otherWritten;
        Keyboard keyboard;
        Mouse mouse;
        Gamepad gamepad;
        CampaignSeat nativeSeat, activeGamepadSeat;
        bool faulted;
        float blockedAt;
        PlayerInputActions secondLive;
        ReadOnlyArray<InputDevice>? secondPrevious;
        InputDevice[] secondWritten;
        int syncScene = int.MinValue;
        string lastSyncState;
        readonly HashSet<string> syncOnce = new HashSet<string>();

        void Awake() {
            armed = Config.Bind("CampaignInput", "Enabled", false,
                "Enable the local split-screen input and gameplay plugin.");
            verboseLog = Config.Bind("CampaignInput", "VerboseLog", false, "Log extra diagnostics for input, prompts and split-screen audio.");
            self = this;
            BindMotor();
            BindAimFix(new HarmonyLib.Harmony("local.scratchcreek.campaigninput.aim"), BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic);
            BindTriggerContext(new HarmonyLib.Harmony("local.scratchcreek.campaigninput.triggers"), BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.DeclaredOnly);
            BindHoltek();
            BindSecondSeat();
            BindGates();
            gamepadCharacter = Config.Bind("CampaignInput", "GamepadCharacter", CampaignSeat.Marcus,
                "Character assigned to the gamepad: Marcus or Tessa. The other character uses keyboard and mouse.");
            storyHostMarcus = Config.Bind("CampaignInput", "StoryHostMarcus", true,
                "Split-screen: whatever the players pick, the game's own player is Marcus and the second seat is Tessa; only the devices follow the picks (the pad player who picks Tessa plays Tessa on the pad, right half). Every chapter was verified this way. false = the pad player's pick becomes the game's own player (stock-like, less tested).");
        }
        internal ConfigEntry<bool> storyHostMarcus;

        void Update() {
            if (armed == null || !armed.Value) { faulted = false; blocked = null; RemoveMotor(); motorAttempted = false; Release(); RemoveHoltek(); return; }
            if (faulted) return;
            try { UpdateSoloLaunch(); UpdateHoltek(); Sync(); ManageMotor(); ManageSecondSeat(); UpdateGuestbook(); UpdateSplitView(); UpdateSeatSelect(); EnforcePadPrompt(); EnforceNativeDevice(); }
            catch (Exception ex) { faulted = true; RemoveMotor(); Release(); RemoveHoltek(); Logger.LogError("Campaign input suspended: " + ex); }
        }

        internal static bool IsLocalOnly(NetworkManager nm) {
            if (nm == null || !nm.IsListening || !nm.IsHost || nm.ConnectedClientsIds.Count != 1 || nm.ConnectedClientsIds[0] != nm.LocalClientId) return false;
            // A one-client host is local-only whether it is the lab's direct loopback transport or
            // the stock Steam/Facepunch host used by a real campaign. A second connection is rejected
            // by the same single-client check.
            return true;
        }

        void NoteSync(string state) {
            var scene = UnityEngine.SceneManagement.SceneManager.GetActiveScene();
            if (syncScene != scene.handle) {
                syncScene = scene.handle;
                lastSyncState = null;
                syncOnce.Clear();
            }
            if (lastSyncState == state) return;
            lastSyncState = state;
            Logger.LogInfo("Campaign Sync [" + scene.name + "]: " + state);
        }

        void NoteSyncOnce(string state) {
            var scene = UnityEngine.SceneManagement.SceneManager.GetActiveScene();
            if (syncScene != scene.handle) {
                syncScene = scene.handle;
                lastSyncState = null;
                syncOnce.Clear();
            }
            if (syncOnce.Add(state)) Logger.LogInfo("Campaign Sync [" + scene.name + "]: " + state);
        }

        void WarnSyncOnce(string text) { if (syncOnce.Add("warn:" + text)) Logger.LogWarning(text); }

        void WaitSync(string state, bool clearBlocked) {
            NoteSync(state);
            if (clearBlocked) blocked = null;
            Release();
        }

        float reapplyAt;
        bool quietRewrite;

        static string twoSeatLastScene;
        void Sync() {
            NoteSyncOnce("entered");
            {
                var sceneNow = UnityEngine.SceneManagement.SceneManager.GetActiveScene().name;
                if (sceneNow != twoSeatLastScene) { if (sceneNow == "MainMenu") TwoSeatSession = false; twoSeatLastScene = sceneNow; }
            }
            var nm = NetworkManager.Singleton;
            var gm = GameplayManager.Instance;
            var fpc = FindNativePlayer(nm);
            if (!IsLocalOnly(nm)) { WaitSync("host/not-single-local", true); return; }
            if (gm == null) { WaitSync("gameplay/no-manager", true); return; }
            if (fpc == null) { WaitSync(PlayerData.GetLocal().survivor == Survivor.None ? "player/selection-pending" : "player/none", true); return; }
            if (!fpc.IsSpawned) { WaitSync("player/not-spawned", true); return; }
            if (!fpc.IsOwner) { WaitSync("player/not-owner", true); return; }
            if (fpc.OwnerClientId != nm.LocalClientId) { WaitSync("player/owner-id-mismatch", true); return; }
            PinHandlers(gm, fpc);
            var gameInput = GameInput.Instance;
            if (gameInput == null) { WaitSync("input/no-game-input", true); return; }
            bool marcus = fpc.transform == gm.marcusTransfrom, tessa = fpc.transform == gm.tessaTransfrom;
            if (marcus == tessa) { WaitSync(marcus ? "role/both-match" : "role/neither-matches", true); return; }
            var seat = marcus ? CampaignSeat.Marcus : CampaignSeat.Tessa;
            var padSeat = gamepadCharacter.Value;
            if (padSeat != CampaignSeat.Marcus && padSeat != CampaignSeat.Tessa) { WaitSync("seat/gamepad-invalid", false); return; }
            if (ActionField == null || ActionField.FieldType != typeof(PlayerInputActions)) throw new InvalidOperationException("Unexpected GameInput action field; no filter applied.");
            var live = (PlayerInputActions)ActionField.GetValue(gameInput);
            if (live == null) { WaitSync("actions/no-wrapper", false); return; }
            if (live.asset == null) { WaitSync("actions/no-asset", false); return; }
            if (!live.Player.Get().enabled) { WaitSync("actions/player-map-disabled", false); return; }
            if (live == blocked) {
                // Blocked leaves BOTH characters on every device, so never stay blocked silently:
                // retry on a timer and keep the reason in the log.
                if (Time.unscaledTime - blockedAt < 2f) { NoteSync("actions/blocked"); return; }
                blocked = null;
            }
            if (native != live || seat != nativeSeat) {
                Release();
                if (!Same(live.Player.Get().devices, Copy(live.devices))) { blocked = live; blockedAt = Time.unscaledTime; NoteSync("actions/existing-device-mask"); WarnSyncOnce("Existing per-map device mask; left unchanged, retrying every 2s. Both seats hear all devices until it clears."); return; }
                native = live; nativeSeat = seat; previous = Snapshot(live.devices);
                keyboard = Keyboard.current; mouse = Mouse.current; gamepad = Gamepad.current;
            } else if (written != null && !Same(native.Player.Get().devices, written)) {
                // The stock game re-binds devices when it swaps control schemes. Only the mask that is
                // actually in effect matters: comparing the asset-level list too made the mod and the
                // game fight every single frame (60 rewrites and 60 log lines per second).
                if (Time.unscaledTime - reapplyAt > 3f) {
                    reapplyAt = Time.unscaledTime;
                    WarnSyncOnce("GameInput device restriction changed elsewhere; re-applying the seat filter.");
                    written = null;
                    quietRewrite = true;
                }
            } else if (written != null) {
                reapplyAt = 0f;
            }
            // A device that was unplugged stays non-null with added == false; a replugged device is a new
            // object. Re-resolve so the seat does not stay deaf (or fall back to an empty mask) forever.
            if (keyboard == null || !keyboard.added) keyboard = Keyboard.current;
            if (mouse == null || !mouse.added) mouse = Mouse.current;
            if (HoltekSelected || gamepad == null || !gamepad.added || gamepad is HoltekSmokePad) gamepad = SelectedPad();
            activeGamepadSeat = padSeat;
            var nativePlan = MakePlan(marcus, tessa);
            var secondPlan = MakePlan(tessa, marcus);
            if (!nativePlan.Eligible || !secondPlan.Eligible) { WaitSync("plan/not-eligible", false); return; }
            var primaryDevices = Devices(nativePlan.Mask);
            if (!EqualsArray(written, primaryDevices)) {
                written = primaryDevices;
                native.devices = new ReadOnlyArray<InputDevice>(written);
                if (!Same(native.Player.Get().devices, written)) {
                    blocked = live; NoteSync("actions/effective-map-rejected"); Release(); blockedAt = Time.unscaledTime; WarnSyncOnce("Effective action map rejected the device filter; restored, retrying every 2s. Both seats hear all devices until it applies."); return;
                }
                if (quietRewrite) quietRewrite = false;
                else {
                    Logger.LogInfo("Native " + seat + " action filter: " + nativePlan.Mask + ". No second actor is controlled yet.");
                    // A key or stick held on a device the seat just lost would otherwise stay "pressed" in this map.
                    // (Not on the quiet re-apply: that can happen mid-carry and must not drop a held Interact.)
                    RestartMap(native, false);
                }
            }
            if (other == null) {
                other = new PlayerInputActions();
                otherWritten = Devices(secondPlan.Mask);
                other.devices = new ReadOnlyArray<InputDevice>(otherWritten);
                other.Player.Enable();
            } else {
                var devices = Devices(secondPlan.Mask);
                if (!EqualsArray(otherWritten, devices)) {
                    otherWritten = devices;
                    other.devices = new ReadOnlyArray<InputDevice>(otherWritten);
                    RestartMap(other, false);
                }
            }
            RestrictSecondaryDevices(secondPlan.Mask);
            KeepNativeScheme(gameInput);
            // Scene start: drop whatever either seat's map still holds from the loading screen / previous scene
            // (players reported a character walking on its own at a chapter start). Keys still physically held
            // are picked up again by the map's initial-state check.
            int sceneHandle = UnityEngine.SceneManagement.SceneManager.GetActiveScene().handle;
            if (inputResetScene != sceneHandle) {
                inputResetScene = sceneHandle;
                RestartMap(native, true); RestartMap(other, true);
                tessaInteractHeld = false; padInteractHeld = false;
                Logger.LogInfo("Seat input maps restarted for the new scene.");
            }
            NoteSync("ready/native-and-other");
        }

        // The second actor's own action asset still listens to every device unless it is told otherwise,
        // which made the gamepad seat spin the keyboard seat as well (and vice versa). Restrict it to the
        // devices of the seat that actually owns it.
        void RestrictSecondaryDevices(DeviceMask mask) {
            // Steam build: one global GameInput for every actor. The second seat has no action asset of
            // its own any more (its frame comes from `other`), so there is nothing to restrict here.
            return;
#pragma warning disable CS0162
            var gm = GameplayManager.Instance;
            var role = nativeSeat == CampaignSeat.Marcus ? gm.tessaTransfrom : gm.marcusTransfrom;
            PlayerInputActions live = null;
            // An empty mask (seat device unplugged) must still be written: returning here left the
            // second actor listening to every device, so the keyboard drove both characters.
            var devices = Devices(mask);
            if (live != secondLive) {
                RestoreSecondary();
                secondLive = live; secondPrevious = Snapshot(live.devices); secondWritten = null;
            }
            if (secondWritten != null && Same(live.devices, secondWritten)) return;
            secondWritten = devices;
            live.devices = new ReadOnlyArray<InputDevice>(devices);
            Logger.LogInfo("Secondary " + role.name + " action filter: " + mask + ".");
        }
#pragma warning restore CS0162

        // Every stock "is this the local player" check reads InteractionHandler.Instance, and each controller
        // caches that singleton in Start. With two local actors both would end up sharing one handler.
        // Keep the singleton on the native seat and give every controller its own handler back.
        void PinHandlers(GameplayManager gm, FirstPersonController nativeFpc) {
            if (HandlerInstanceField == null || instanceScopeDepth > 0) return;
            var h = nativeFpc.GetComponent<InteractionHandler>();
            if (h != null && !ReferenceEquals(HandlerInstanceField.GetValue(null), h)) {
                HandlerInstanceField.SetValue(null, h);
                NoteSyncOnce("handler/pinned-native");
            }
            if (FpcHandlerField == null) return;
            FixOwnHandler(gm.marcusTransfrom);
            FixOwnHandler(gm.tessaTransfrom);
        }
        void FixOwnHandler(Transform role) {
            if (role == null) return;
            var c = role.GetComponent<FirstPersonController>();
            var own = role.GetComponent<InteractionHandler>();
            if (c == null || own == null) return;
            if (!ReferenceEquals(FpcHandlerField.GetValue(c), own)) {
                FpcHandlerField.SetValue(c, own);
                NoteSyncOnce("handler/own-" + role.name);
            }
        }

        // The stock HUD shows key glyphs for GameInput's "current device". While the seat filter was not yet
        // applied (loading, prologue) the second player's keyboard could become current, so the first
        // player's half showed keyboard keys for a gamepad. Put it back on a device the native seat owns.
        static readonly FieldInfo CurrentDeviceField = HarmonyLib.AccessTools.Field(typeof(GameInput), "currentDevice");
        void KeepNativeScheme(GameInput gameInput) {
            if (CurrentDeviceField == null || written == null || written.Length == 0) return;
            var current = CurrentDeviceField.GetValue(gameInput) as InputDevice;
            if (current != null && NativeSeatOwns(current)) return;
            InputDevice pick = null;
            for (int i = 0; i < written.Length; i++) if (written[i] != null && written[i].added) { pick = written[i]; break; }
            if (pick == null) return;
            CurrentDeviceField.SetValue(gameInput, pick);
            try { GameInput.ControlSchemeChanged.Invoke(); } catch (Exception ex) { WarnSyncOnce("Control scheme refresh failed: " + ex.Message); }
        }

        internal static FirstPersonController FindNativePlayer(NetworkManager nm) {
            if (!IsLocalOnly(nm)) return null;
            FirstPersonController direct = null;
            if (nm.ConnectedClients.TryGetValue(nm.LocalClientId, out var client) && client.PlayerObject != null)
                direct = client.PlayerObject.GetComponent<FirstPersonController>();
            if (direct != null) return direct;
            // Campaign scenes may attach the controller to a role marker/child rather than to the
            // NGO PlayerObject root. Fall back to the locally owned actor for the selected survivor.
            var gm = GameplayManager.Instance;
            if (gm == null || !gm.IsSpawned) return null;
            var survivor = PlayerData.GetLocal().survivor;
            var role = survivor == Survivor.Marcus ? gm.marcusTransfrom :
                survivor == Survivor.Tessa ? gm.tessaTransfrom : null;
            return OwnedRoleController(nm, role);
        }

        static FirstPersonController OwnedRoleController(NetworkManager nm, Transform role) {
            if (role == null) return null;
            var fpc = role.GetComponent<FirstPersonController>();
            if (fpc == null || !fpc.IsSpawned || !fpc.IsOwner || fpc.OwnerClientId != nm.LocalClientId) return null;
            var obj = fpc.NetworkObject;
            var spawns = nm.SpawnManager;
            return obj != null && spawns != null && spawns.SpawnedObjects.TryGetValue(obj.NetworkObjectId, out var registered) && registered == obj ? fpc : null;
        }
        // Only exposes a detached action frame. It does not dispatch interaction or change any actor.
        public bool TryReadOtherSeat(out CampaignSeatFrame frame) => ReadOtherSeat(false, out frame);
        internal bool ReadOtherSeat(bool allowNeutral, out CampaignSeatFrame frame) {
            frame = default;
            if (native == null || other == null || written == null || otherWritten == null) return false;
            if (!Same(native.devices, written) || !Same(native.Player.Get().devices, written)) return false;
            var next = nativeSeat == CampaignSeat.Marcus ? CampaignSeat.Tessa : CampaignSeat.Marcus;
            var kind = next == activeGamepadSeat ? CampaignDevice.Gamepad : CampaignDevice.KeyboardMouse;
            bool present = otherWritten.Length > 0;
            for (int i = 0; i < otherWritten.Length; i++) present &= otherWritten[i].added;
            if (!present) {
                if (!allowNeutral) return false;
                frame = new CampaignSeatFrame(next, kind, Vector2.zero, Vector2.zero, false, false);
                return true;
            }
            var p = other.Player;
            frame = new CampaignSeatFrame(next, kind, p.Move.ReadValue<Vector2>(), p.Look.ReadValue<Vector2>(),
                p.Interact.WasPressedThisFrame(), p.Jump.WasPressedThisFrame());
            return true;
        }
        internal bool NativeSeatOwns(InputDevice device) {
            if (device == null || written == null || native == null) return true;
            for (int i = 0; i < written.Length; i++) if (ReferenceEquals(written[i], device)) return true;
            return false;
        }
        internal bool SeatFilterReady => written != null && native != null;
        internal bool BridgeEnabled => armed != null && armed.Value && !faulted;
        DevicePlan MakePlan(bool m, bool t) => SeatDevicePolicy.Plan(true, true, true, true, m, t, activeGamepadSeat == CampaignSeat.Marcus,
            keyboard != null && keyboard.added, mouse != null && mouse.added, gamepad != null && gamepad.added);
        InputDevice[] Devices(DeviceMask mask) {
            if (mask == (DeviceMask.Keyboard | DeviceMask.Mouse)) return new InputDevice[] { keyboard, mouse };
            if (mask == DeviceMask.Keyboard) return new InputDevice[] { keyboard };
            if (mask == DeviceMask.Mouse) return new InputDevice[] { mouse };
            if (mask == DeviceMask.Gamepad) return new InputDevice[] { gamepad };
            return Array.Empty<InputDevice>();
        }
        static ReadOnlyArray<InputDevice>? Snapshot(ReadOnlyArray<InputDevice>? devices) => devices.HasValue ?
            (ReadOnlyArray<InputDevice>?)new ReadOnlyArray<InputDevice>(Copy(devices)) : null;
        static InputDevice[] Copy(ReadOnlyArray<InputDevice>? devices) {
            if (!devices.HasValue) return null;
            var a = new InputDevice[devices.Value.Count];
            for (int i = 0; i < a.Length; i++) a[i] = devices.Value[i];
            return a;
        }
        static bool Same(ReadOnlyArray<InputDevice>? devices, InputDevice[] expected) {
            if (!devices.HasValue || expected == null) return !devices.HasValue && expected == null;
            if (devices.Value.Count != expected.Length) return false;
            for (int i = 0; i < expected.Length; i++) if (!ReferenceEquals(devices.Value[i], expected[i])) return false;
            return true;
        }
        static bool EqualsArray(InputDevice[] a, InputDevice[] b) {
            if (a == null || b == null || a.Length != b.Length) return a == null && b == null;
            for (int i = 0; i < a.Length; i++) if (!ReferenceEquals(a[i], b[i])) return false;
            return true;
        }
        void RestoreSecondary() {
            var l = secondLive; var w = secondWritten; var prev = secondPrevious;
            secondLive = null; secondWritten = null; secondPrevious = null;
            if (l == null || w == null || l.asset == null || !Same(l.devices, w)) return;
            try { l.devices = prev; }
            catch (Exception ex) { Logger.LogWarning("Could not release secondary device filter: " + ex.Message); }
        }

        void Release() {
            RestoreSecondary();
            if (native != null && native.asset != null && written != null && Same(native.devices, written)) {
                try { native.devices = previous; }
                catch (Exception ex) { Logger.LogWarning("Could not release owned device filter: " + ex.Message); }
            }
            native = null; written = null; previous = null;
            var source = other; other = null; otherWritten = null;
            if (source != null) {
                try { source.Player.Disable(); }
                finally { source.Dispose(); }
            }
            keyboard = null; mouse = null; gamepad = null;
        }
        int inputResetScene = int.MinValue;
        void RestartMap(PlayerInputActions actions, bool quiet) {
            if (actions == null) return;
            try {
                var map = actions.Player.Get();
                if (map == null || !map.enabled) return;
                map.Disable(); map.Enable();
            } catch (Exception ex) { WarnSyncOnce("Input map restart failed: " + ex.Message); }
        }
        void OnDisable() { RemoveMotor(); Release(); RemoveHoltek(); motorAttempted = false; }
    }
}
