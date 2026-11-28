using System;
using System.Reflection;
using BepInEx;
using BepInEx.Bootstrap;
using BepInEx.Configuration;
using HarmonyLib;
using Unity.Netcode;
using Unity.Netcode.Transports.UTP;
using UnityEngine;
using UnityEngine.SceneManagement;

namespace ScratchCreek.SecondaryRig {
    using Scene = UnityEngine.SceneManagement.Scene;
    [BepInPlugin("local.scratchcreek.secondaryrig", "Scratch Creek Secondary Rig", "1.0.0")]
    [BepInDependency("local.scratchcreek.campaigninput", "1.0.0")]
    public sealed class SecondaryRig : BaseUnityPlugin {
        const string InputId = "local.scratchcreek.campaigninput";
        const string MotorId = InputId + ".secondmotor";
        static readonly MethodInfo ControllerUpdate = AccessTools.DeclaredMethod(typeof(FirstPersonController), "Update", Type.EmptyTypes);
        static readonly ConfigDefinition InputEnabled = new ConfigDefinition("CampaignInput", "Enabled");
        static readonly ConfigDefinition MotorEnabled = new ConfigDefinition("CampaignInput", "ExperimentalSecondMotor");
        static readonly Rect Full = new Rect(0, 0, 1, 1), Left = new Rect(0, 0, .5f, 1), Right = new Rect(.5f, 0, .5f, 1);
        ConfigEntry<bool> armed;
        State state;
        long epoch, attempted, resolveLogged = -1;
        string resolveNote, spawnScene;
        int spawnAttempts;
        double spawnNextTry;
        int sceneHandle = int.MinValue;
        bool wasArmed, wasListening, scopeWarned;
        GameplayManager observedGame, boundGame;
        NetworkManager observedNet, boundNet;
        FirstPersonController primary, clone;
        InteractionHandler cloneHandler;
        Transform root;
        GameObject staging;
        NetworkObject ownedNet;
        Camera mainCamera, secondCamera;
        Rect savedRect;
        bool rectLeased, oppositeIsMarcus;
        Harmony hooks;
        FieldInfo prefabField, spawnMarcus, spawnTessa, fpcHandler;
        MethodInfo jump, crouch;
        Type voiceType, dialogueType;
        static SecondaryRig active;

        // --- two-way body visibility (owner path hides the local player's own model) ---
        static readonly BindingFlags Private = BindingFlags.Instance | BindingFlags.NonPublic;
        static readonly FieldInfo VisualObjectField = typeof(PlayerVisual).GetField("playerVisual", Private);
        static readonly FieldInfo SurvivorsField = typeof(PlayerVisual).GetField("survivors", Private);
        static readonly FieldInfo ThisVisualField = typeof(PlayerVisual).GetField("thisVisualIndex", Private);
        static readonly FieldInfo OtherVisualField = typeof(PlayerVisual).GetField("otherVisualIndex", Private);
        static readonly FieldInfo AnimatorField = typeof(PlayerVisual).GetField("playerAnimator", Private);
        static readonly FieldInfo LookAtField = typeof(PlayerVisual).GetField("lookAtIK", Private);
        static readonly FieldInfo IkField = typeof(PlayerVisual).GetField("ik", Private);
        static readonly FieldInfo RightPoserField = typeof(PlayerVisual).GetField("rightHandPoser", Private);
        static readonly FieldInfo LeftPoserField = typeof(PlayerVisual).GetField("leftHandPoser", Private);
        static readonly FieldInfo HeadBoneField = typeof(PlayerVisual).GetField("headBone", Private);
        static readonly FieldInfo GrounderField = typeof(PlayerVisual).GetField("grounder", Private);
        PlayerVisual primaryVisual, cloneVisual;
        Renderer[] primaryRenderers, cloneRenderers;
        bool visualsOn;
        // Partner-view: both actors are local owners, so PlayerVisual's remote-only pose code (walk/run/crouch
        // animation, sitting, hand IK on held items, head look) never ran. RigVisualView asks this.
        internal static bool IsRigVisual(PlayerVisual v) {
            var a = active;
            return a != null && a.visualsOn && v != null && (ReferenceEquals(v, a.primaryVisual) || ReferenceEquals(v, a.cloneVisual));
        }
        bool seatTried;
        bool splitActive;
        string seatScene;
        string cameraNote;
        double cameraNextReport;
        readonly System.Collections.Generic.List<Action> unwire = new System.Collections.Generic.List<Action>();

        ConfigEntry<bool> secondInteractions, allowSeated;
        void Awake() {
            armed = Config.Bind("SecondaryRig", "Enabled", false,
                "Enable the second character rig and camera for local split-screen.");
            secondInteractions = Config.Bind("SecondaryRig", "SecondSeatInteractions", true,
                "Let the secondary actor track and use interactables (the input bridge drives its keys).");
            allowSeated = Config.Bind("SecondaryRig", "AllowSeatedPrimary", true,
                "Keep the rig up while the primary is seated (car chapters), instead of waiting for free movement.");
        }

        // ParsonageDark loads a "Dream" scene additively for the dreaming survivor and makes it the active scene; the
        // chapter (and the other survivor) stay in the gameplay manager's scene. Treat that scene as the story scene.
        // Stock switches the dreamer's controller and camera off half a second before the dream scene is loaded.
        static readonly FieldInfo MarcusInDreamField = AccessTools.Field(typeof(GameplayManagerParsonageDark), "marcusInDream");
        static bool InDream() {
            if (SceneManager.GetActiveScene().name == "Dream" || SceneManager.GetSceneByName("Dream").isLoaded) return true;
            var gm = GameplayManager.Instance as GameplayManagerParsonageDark;
            try { return gm != null && MarcusInDreamField != null && (bool)MarcusInDreamField.GetValue(gm); } catch { return false; }
        }
        static Scene StoryScene() {
            var a = SceneManager.GetActiveScene();
            if (a.name == "Dream") { var gm = GameplayManager.Instance; if (gm != null && gm.gameObject.scene.isLoaded) return gm.gameObject.scene; }
            return a;
        }
        bool dreamSplit, peepSplit;
        static readonly System.Reflection.FieldInfo DoorPeepCamField = HarmonyLib.AccessTools.Field(typeof(Door), "peepholeCamera");
        static readonly System.Reflection.FieldInfo InteractableFpcField = HarmonyLib.AccessTools.Field(typeof(Interactable), "firstPersonController");
        static FirstPersonController PeeperOf(Camera peep) {
            if (DoorPeepCamField == null || InteractableFpcField == null) return null;
            foreach (var d in UnityEngine.Object.FindObjectsByType<Door>(FindObjectsSortMode.None)) {
                var pc = DoorPeepCamField.GetValue(d) as PeepholeCamera;
                if (pc != null && pc.gameObject == peep.gameObject) return InteractableFpcField.GetValue(d) as FirstPersonController;
            }
            return null;
        }
        static Camera ActivePeepholeCamera() {
            foreach (var pc in UnityEngine.Object.FindObjectsByType<PeepholeCamera>(FindObjectsSortMode.None)) {
                if (pc == null || !pc.gameObject.activeInHierarchy) continue;
                var c = pc.GetComponent<Camera>();
                if (c != null && c.enabled && c.targetTexture == null) return c;
            }
            return null;
        }

        void LateUpdate() {
            var scene = StoryScene();
            var nm = NetworkManager.Singleton;
            var gm = GameplayManager.Instance;
            bool on = armed != null && armed.Value;
            bool listening = nm != null && nm.IsListening;
            if (sceneHandle != scene.handle || observedNet != nm || observedGame != gm || wasArmed != on || wasListening != listening) {
                epoch++; sceneHandle = scene.handle; observedNet = nm; observedGame = gm; wasArmed = on; wasListening = listening; scopeWarned = false;
            }
            var player = ResolvePrimary(scene, nm, gm, on);
            if (on && player == null && resolveNote == "players not set up yet") AskSceneToSpawn(gm, scene);
            if (on && player == null && resolveNote != null && resolveLogged != epoch) {
                resolveLogged = epoch;
                Logger.LogInfo("Secondary rig waiting: " + resolveNote + ".");
            }
            bool allowed = player != null;
            bool otherMarcus = allowed && player.transform == gm.tessaTransfrom;
            object slot = allowed ? ReadRole(gm, otherMarcus) : null;
            bool intact = ownedNet != null && ownedNet.IsSpawned && ownedNet.IsOwner && root != null &&
                ReferenceEquals(slot, root) && boundGame == gm && primary == player && (ReadyCameras() || (mainCamera != null && secondCamera != null && mainCamera != secondCamera && (InDream() || CanRender(mainCamera) || CanRender(secondCamera) || ActivePeepholeCamera() != null))) &&
                (!rectLeased || !splitActive || (mainCamera.rect == Left && secondCamera.rect == Right));
            if (state == State.Live) MaintainViewport();
            if (state == State.Live) TrySeatSecondary();
            if (state == State.Live) ReportCameras();
            var plan = RigPolicy.Decide(state, attempted, epoch, allowed, slot != null, intact);
            if (plan == Plan.Remove) { state = State.Removing; Remove(); return; }
            if (state == State.Removing) { if (ownedNet == null || !ownedNet.IsSpawned) Remove(); return; }
            if (plan == Plan.Prepare) Spawn(nm, gm, player, otherMarcus);
        }

        // Direct scene jumps skip the stock spawn handshake, so the campaign scenes never build their
        // players. Ask the scene once per load, at most a few times, until the local actor exists.
        void AskSceneToSpawn(GameplayManager gm, Scene scene) {
            if (gm == null || !gm.IsSpawned || gm.gameObject.scene != scene) return;
            if (spawnScene != scene.name) { spawnScene = scene.name; spawnAttempts = 0; spawnNextTry = 0; }
            if (spawnAttempts >= 5 || Time.realtimeSinceStartupAsDouble < spawnNextTry) return;
            spawnAttempts++;
            spawnNextTry = Time.realtimeSinceStartupAsDouble + 2.0;
            Logger.LogInfo("Scene " + scene.name + ": asking for players (attempt " + spawnAttempts + ").");
            gm.SpawnPlayers();
        }

        FirstPersonController ResolvePrimary(Scene scene, NetworkManager nm, GameplayManager gm, bool on) {
            resolveNote = null;
            if (!on) { resolveNote = "rig disabled"; return null; }
            if (gm == null || gm.gameObject.scene != scene) { resolveNote = "no gameplay manager in " + scene.name; return null; }
            if (scene.name == "MainMenu") { resolveNote = "title screen"; return null; }
            // The credits roll has a gameplay manager but no players to play (stock spawns nobody there).
            if (scene.name == "Credits") { resolveNote = "credits"; return null; }
            if (!BridgeFlags()) { resolveNote = "bridge flags off"; return null; }
            if (!LocalHost(nm)) { resolveNote = "not a local host"; return null; }
            if (!MotorInstalled()) { resolveNote = "second motor not installed"; return null; }
            if (!gm.IsPlayerSetupReady()) { resolveNote = "players not set up yet"; return null; }
            if (!nm.ConnectedClients.TryGetValue(nm.LocalClientId, out var client)) { resolveNote = "no local client record"; return null; }
            var fpc = client.PlayerObject == null ? null : client.PlayerObject.GetComponent<FirstPersonController>();
            if (fpc == null) fpc = RoleFallback(nm, gm);
            if (fpc == null) { resolveNote = "no local player object"; return null; }
            if (!fpc.IsSpawned || !fpc.IsOwner || fpc.OwnerClientId != nm.LocalClientId) { resolveNote = "local player is not an owned spawned actor"; return null; }
            if (GameInput.Instance == null) { resolveNote = "no shared GameInput"; return null; }
            // While dreaming the stock disables the dreamer's controller and camera; the actor itself stays.
            // (The dark parsonage switches it back on only after the dream scene has finished unloading.)
            if (fpc.playerCamera == null || (!fpc.isActiveAndEnabled && !InDream() && !(gm is GameplayManagerParsonageDark && fpc.gameObject.activeInHierarchy)))
            { resolveNote = "player camera or controller inactive"; return null; }
            if (fpc.GetCurrentSeat() != null && !(allowSeated != null && allowSeated.Value)) { resolveNote = "primary is seated"; return null; }
            bool m = fpc.transform == gm.marcusTransfrom, t = fpc.transform == gm.tessaTransfrom;
            var handler = fpc.GetComponent<InteractionHandler>();
            if (m == t) { resolveNote = "primary is not bound to exactly one survivor role"; return null; }
            if (handler == null || handler != InteractionHandler.Instance) { resolveNote = "primary interaction handler is not the local instance"; return null; }
            return fpc;
        }
        static bool BridgeFlags() => Chainloader.PluginInfos.TryGetValue(InputId, out var info) && info.Instance != null &&
            info.Instance.Config.TryGetEntry<bool>(InputEnabled, out var input) && input.Value &&
            info.Instance.Config.TryGetEntry<bool>(MotorEnabled, out var motor) && motor.Value;

        // Campaign builds may place the controller below the NGO PlayerObject. Try the role marker
        // for the survivor this client actually selected before declaring the player absent.
        static FirstPersonController RoleFallback(NetworkManager nm, GameplayManager gm) {
            var survivor = PlayerData.GetLocal().survivor;
            var role = survivor == Survivor.Marcus ? gm.marcusTransfrom :
                survivor == Survivor.Tessa ? gm.tessaTransfrom : null;
            if (role == null) return null;
            var fpc = role.GetComponent<FirstPersonController>();
            if (fpc == null || !fpc.IsSpawned || !fpc.IsOwner || fpc.OwnerClientId != nm.LocalClientId) return null;
            var spawns = nm.SpawnManager;
            var obj = fpc.NetworkObject;
            return spawns != null && obj != null && spawns.SpawnedObjects.TryGetValue(obj.NetworkObjectId, out var registered) && registered == obj ? fpc : null;
        }
        static bool MotorInstalled() {
            var info = ControllerUpdate == null ? null : Harmony.GetPatchInfo(ControllerUpdate);
            if (info == null) return false;
            foreach (string owner in info.Owners) if (owner == MotorId) return true;
            return false;
        }
        static bool LocalHost(NetworkManager nm) {
            // One local host client is enough. The lab uses direct loopback, a real campaign uses
            // the stock Steam/Facepunch transport; both are covered by the single-client check.
            return nm != null && nm.IsHost && nm.IsListening && nm.ConnectedClientsIds.Count == 1 && nm.ConnectedClientsIds[0] == nm.LocalClientId;
        }
        static Transform ReadRole(GameplayManager gm, bool m) => m ? gm.marcusTransfrom : gm.tessaTransfrom;
        static void SetRole(GameplayManager gm, bool m, Transform value) { if (m) gm.marcusTransfrom = value; else gm.tessaTransfrom = value; }
        static FieldInfo Field(Type t, string name, Type fieldType) {
            var f = AccessTools.DeclaredField(t, name);
            if (f == null || f.FieldType != fieldType) throw new MissingFieldException(t.FullName, name);
            return f;
        }
        static MethodInfo Method(Type t, string name, params Type[] args) {
            var m = AccessTools.DeclaredMethod(t, name, args);
            if (m == null || m.ReturnType != typeof(void)) throw new MissingMethodException(t.FullName, name);
            return m;
        }
        static HarmonyMethod Hook(string name) => new HarmonyMethod(typeof(SecondaryRig).GetMethod(name, BindingFlags.Static | BindingFlags.NonPublic));
        void Preflight() {
            if (hooks != null) return;
            var gm = typeof(GameplayManager); var fpc = typeof(FirstPersonController);
            prefabField = Field(gm, "playerPrefab", typeof(Transform));
            spawnMarcus = Field(gm, "maleSpawnT", typeof(Transform)); spawnTessa = Field(gm, "femaleSpawnT", typeof(Transform));
            fpcHandler = Field(fpc, "interactionHandler", typeof(InteractionHandler));
            jump = Method(fpc, "GameInput_OnJump");
            crouch = Method(fpc, "GameInput_OnCrouch");
            var awake = Method(fpc, "Awake"); var start = Method(fpc, "Start");
            var handlerSpawn = Method(typeof(InteractionHandler), "OnNetworkSpawn");
            voiceType = typeof(FirstPersonController).Assembly.GetType("DissonanceCustomPlayer", true);
            dialogueType = Type.GetType("PixelCrushers.DialogueSystem.DialogueActor, Assembly-CSharp-firstpass", true);
            var audioSpawn = Method(typeof(PlayerAudioManager), "OnNetworkSpawn");
            var voiceSpawn = Method(voiceType, "OnNetworkSpawn");
            var dialogueAwake = Method(dialogueType, "Awake");
            var subtitle = Type.GetType("PixelCrushers.DialogueSystem.Subtitle, Assembly-CSharp-firstpass", true);
            var relay = Method(typeof(PlayerConversationRelay), "OnConversationLineEnd", subtitle);
            hooks = new Harmony("local.scratchcreek.secondaryrig.lifecycle");
            try {
                hooks.Patch(awake, postfix: Hook(nameof(AfterActorAwake)));
                hooks.Patch(start, postfix: Hook(nameof(AfterActorStart)));
                hooks.Patch(handlerSpawn, prefix: Hook(nameof(BeforeHandlerSpawn)));
                var isolate = Hook(nameof(BeforeSecondaryService));
                hooks.Patch(audioSpawn, prefix: isolate);
                hooks.Patch(voiceSpawn, prefix: isolate);
                hooks.Patch(dialogueAwake, prefix: isolate);
                hooks.Patch(relay, prefix: isolate);
                try { RigVisualView.Apply(hooks, Logger); } catch (Exception ex) { Logger.LogWarning("Partner pose view unavailable: " + ex.Message); }
                active = this;
            } catch { hooks.UnpatchSelf(); hooks = null; throw; }
        }
        static void AfterActorAwake(FirstPersonController __instance) {
            if (active != null && __instance == active.clone) active.DetachInput(__instance);
        }
        void DetachInput(FirstPersonController actor) {
            // Steam build: buttons are static ActionEX events on the one global GameInput.
            if (actor == null || jump == null || crouch == null) return;
            GameInput.Jump.Unsubscribe((Action)jump.CreateDelegate(typeof(Action), actor));
            GameInput.CrouchToggle.Unsubscribe((Action)crouch.CreateDelegate(typeof(Action), actor));
        }
        static void AfterActorStart(FirstPersonController __instance) {
            if (active != null && __instance == active.clone) active.fpcHandler.SetValue(__instance, active.cloneHandler);
        }
        static bool BeforeHandlerSpawn(InteractionHandler __instance) {
            if (active == null || __instance != active.cloneHandler) return true;
            return active.secondInteractions == null || active.secondInteractions.Value;
        }
        static bool BeforeSecondaryService(Component __instance) => active == null || active.root == null || __instance.transform != active.root;
        void IsolateServices() {
            var voice = root.GetComponent(voiceType) as Behaviour;
            var dialogue = root.GetComponent(dialogueType) as Behaviour;
            var audio = root.GetComponent<PlayerAudioManager>();
            var relay = root.GetComponent<PlayerConversationRelay>();
            if (voice == null || dialogue == null || audio == null || relay == null)
                throw new InvalidOperationException("Secondary prefab differs from the audited voice/audio/dialogue layout.");
            voice.enabled = false; dialogue.enabled = false; audio.enabled = false; relay.enabled = false;
        }
        static bool CanRender(Camera c) => c != null && c.isActiveAndEnabled && c.targetTexture == null && c.targetDisplay == 0;
        bool ReadyCameras() => CanRender(mainCamera) && CanRender(secondCamera) && mainCamera != secondCamera;

        // The stock PlayerVisual hides the owning player's own model, and in this rig both actors are
        // local owners, so nobody could see anybody. Reveal each body for the other camera only.
        static string[] SurvivorBodyField = { "body" };
        static void RevealBody(PlayerVisual visual, bool male)
        {
            if (visual == null || SurvivorsField == null) return;
            var survivors = SurvivorsField.GetValue(visual) as Array;
            if (survivors == null || survivors.Length < 2) throw new InvalidOperationException("Survivor table missing on PlayerVisual.");
            // Steam build: survivors[0] is Marcus, survivors[1] is Tessa (SetOtherSurvivorMesh: local Tessa
            // shows index 0 for the other player). The old build had them the other way round.
            int own = male ? 0 : 1;
            for (int i = 0; i < survivors.Length; i++)
            {
                object entry = survivors.GetValue(i);
                GameObject body = SurvivorPart(entry, "body") as GameObject;
                if (body != null) body.SetActive(i == own);
            }
            object chosen = survivors.GetValue(own);
            if (ThisVisualField != null) ThisVisualField.SetValue(visual, own == 0 ? 1 : 0);
            if (OtherVisualField != null) OtherVisualField.SetValue(visual, own);
            GameObject ownBody = SurvivorPart(chosen, "body") as GameObject;
            if (ownBody != null)
            {
                // Bind the components the owner path never bound, using field types so no extra
                // assembly reference (RootMotion) is needed at compile time.
                BindComponent(visual, AnimatorField, ownBody);
                BindComponent(visual, LookAtField, ownBody);
                BindComponent(visual, IkField, ownBody);
            }
            CopyPart(chosen, "rightHandPoser", visual, RightPoserField);
            CopyPart(chosen, "leftHandPoser", visual, LeftPoserField);
            CopyPart(chosen, "headBone", visual, HeadBoneField);
            CopyPart(chosen, "grounder", visual, GrounderField);
            object holder = VisualObjectField == null ? null : VisualObjectField.GetValue(visual);
            GameObject visualObject = holder as GameObject;
            if (visualObject != null) visualObject.SetActive(true);
        }
        static object SurvivorPart(object entry, string name)
        {
            if (entry == null) return null;
            var f = entry.GetType().GetField(name, BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic);
            return f == null ? null : f.GetValue(entry);
        }
        static void CopyPart(object entry, string name, PlayerVisual visual, FieldInfo target)
        {
            if (target == null) return;
            object value = SurvivorPart(entry, name);
            if (value != null) target.SetValue(visual, value);
        }
        static void BindComponent(PlayerVisual visual, FieldInfo target, GameObject body)
        {
            if (target == null || body == null) return;
            var component = body.GetComponent(target.FieldType);
            if (component != null) target.SetValue(visual, component);
        }
        static Renderer[] BodyRenderers(PlayerVisual visual)
        {
            object holder = VisualObjectField == null ? null : VisualObjectField.GetValue(visual);
            var visualObject = holder as GameObject;
            return visualObject == null ? new Renderer[0] : visualObject.GetComponentsInChildren<Renderer>(true);
        }
        static void SetRenderers(Renderer[] renderers, bool on)
        {
            if (renderers == null) return;
            for (int i = 0; i < renderers.Length; i++) if (renderers[i] != null) renderers[i].enabled = on;
        }
        static Transform FieldTransform(object owner, string fieldName)
        {
            if (owner == null) return null;
            for (var type = owner.GetType(); type != null && type != typeof(object); type = type.BaseType)
            {
                var field = type.GetField(fieldName, BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic);
                if (field == null) continue;
                var value = field.GetValue(owner);
                var component = value as Component;
                if (component != null) return component.transform;
                var transform = value as Transform;
                if (transform != null) return transform;
            }
            return null;
        }

        // The stock game places the second survivor on a per-map marker (Suburb uses tessaTransfrom /
        // marcusTransfrom), which is not the same as the generic male/femaleSpawnT pair.
        static Transform SceneMarker(string fieldName)
        {
            var scene = SceneManager.GetActiveScene();
            foreach (var rootObject in scene.GetRootGameObjects())
            {
                foreach (var behaviour in rootObject.GetComponentsInChildren<MonoBehaviour>(true))
                {
                    if (behaviour == null) continue;
                    var field = behaviour.GetType().GetField(fieldName, BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic);
                    if (field == null || field.FieldType != typeof(Transform)) continue;
                    var value = field.GetValue(behaviour) as Transform;
                    if (value != null && value.gameObject.scene == scene) return value;
                }
            }
            return null;
        }

        // Scenes swap in their own cameras (cars, cutscenes). Report the live camera set so the split
        // behaviour is explained by data instead of guessing.
        void ReportCameras() {
            if (Time.realtimeSinceStartupAsDouble < cameraNextReport) return;
            cameraNextReport = Time.realtimeSinceStartupAsDouble + 2.0;
            var text = new System.Text.StringBuilder();
            foreach (var camera in Camera.allCameras) {
                if (camera == null) continue;
                text.Append(camera.name).Append(camera == mainCamera ? "(main)" : camera == secondCamera ? "(second)" : "")
                    .Append(" rect=").Append(camera.rect).Append(" depth=").Append(camera.depth)
                    .Append(" target=").Append(camera.targetTexture == null ? "screen" : "texture").Append("; ");
            }
            var note = text.ToString();
            if (note == cameraNote) return;
            cameraNote = note;
            Logger.LogInfo("Cameras: " + note);
        }

        // Scripted moments (peepholes, cutscenes, sitting) disable one of the two cameras. A half-screen
        // rectangle would then show a dead half, so give the surviving view the whole window instead.
        void MaintainViewport() {
            if (!rectLeased || mainCamera == null || secondCamera == null) return;
            bool mainLive = mainCamera.enabled && mainCamera.gameObject.activeInHierarchy;
            bool secondLive = secondCamera.enabled && secondCamera.gameObject.activeInHierarchy;
            // Peephole: the peeper (the door's controller) sees the peephole camera on their own half, the other seat keeps
            // playing (or dreaming) on theirs.
            var peep = ActivePeepholeCamera();
            var peeper = peep == null ? null : PeeperOf(peep);
            if (peeper != null && (ReferenceEquals(peeper, primary) || ReferenceEquals(peeper, clone))) {
                var half = ReferenceEquals(peeper, primary) ? Left : Right;
                if (peep.rect != half) peep.rect = half;
                if (InDream()) {
                    var rest = half == Left ? Right : Left;
                    foreach (var c in Camera.allCameras)
                        if (c != null && c.gameObject.scene.name == "Dream" && c.targetTexture == null && c.rect != rest) c.rect = rest;
                }
                if (mainCamera.rect != Left) mainCamera.rect = Left;
                if (secondCamera.rect != Right) secondCamera.rect = Right;
                if (!peepSplit) { peepSplit = true; splitActive = true; Logger.LogInfo("Peephole split: peephole view on the " + (half == Left ? "left" : "right") + " half."); }
                return;
            }
            // Dream: the dreamer sees the dream scene's own camera on their half, the other seat keeps playing on theirs.
            if (InDream() && secondLive != mainLive) {
                var dreamRect = mainLive ? Right : Left;
                foreach (var c in Camera.allCameras)
                    if (c != null && c.gameObject.scene.name == "Dream" && c.targetTexture == null && c.rect != dreamRect) c.rect = dreamRect;
                if (mainCamera.rect != Left) mainCamera.rect = Left;
                if (secondCamera.rect != Right) secondCamera.rect = Right;
                if (!dreamSplit) { dreamSplit = true; splitActive = true; Logger.LogInfo("Dream split: the dreamer's dream camera on the left, the other seat on the right."); }
                return;
            }
            if (dreamSplit) { dreamSplit = false; splitActive = !(mainLive && secondLive); Logger.LogInfo("Dream split ended."); }
            if (peepSplit) {
                peepSplit = false; splitActive = !(mainLive && secondLive);
                foreach (var pc in UnityEngine.Object.FindObjectsByType<PeepholeCamera>(FindObjectsInactive.Include, FindObjectsSortMode.None)) { var c = pc == null ? null : pc.GetComponent<Camera>(); if (c != null) c.rect = new Rect(0f, 0f, 1f, 1f); }
                Logger.LogInfo("Peephole split ended.");
            }
            bool wantSplit = mainLive && secondLive;
            if (wantSplit == splitActive) return;
            splitActive = wantSplit;
            if (wantSplit) {
                mainCamera.rect = Left; secondCamera.rect = Right;
                Logger.LogInfo("Split view resumed.");
            } else {
                mainCamera.rect = savedRect; secondCamera.rect = savedRect;
                Logger.LogInfo("Single view while a camera is scripted; split paused.");
            }
        }

        // Co-op chapters drive a car with both survivors inside. The stock setup seats only the connected
        // client, so the secondary actor is left standing at a spawn marker. Seat her in the free seat.
        void TrySeatSecondary() {
            if (primary == null || clone == null || cloneHandler == null || boundGame == null) return;
            if (primary.GetCurrentSeat() == null || clone.GetCurrentSeat() != null) return;
            var scene = SceneManager.GetActiveScene().name;
            if (seatTried && seatScene == scene) return;
            var manager = FieldObject(boundGame, "carSeatManager");
            if (manager == null) return;
            var seats = Invoke(manager, "GetSeats") as Array;
            if (seats == null || seats.Length == 0) return;
            int female = FemaleSeatId(boundGame);
            seatTried = true; seatScene = scene;
            for (int i = 0; i < seats.Length; i++) {
                var seat = seats.GetValue(i);
                if (seat == null) continue;
                int id = Invoke(seat, "GetSeatID") is int value ? value : -1;
                if (female >= 0 && id != female) continue;
                var method = seat.GetType().GetMethod("Interacted", new[] { typeof(InteractionHandler) });
                if (method == null) continue;
                method.Invoke(seat, new object[] { cloneHandler });
                Logger.LogInfo("Secondary seated in car seat " + id + ".");
                return;
            }
        }
        static object Invoke(object target, string name) {
            var method = target.GetType().GetMethod(name, BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic);
            return method == null ? null : method.Invoke(target, null);
        }
        static object FieldObject(object owner, string name) {
            if (owner == null) return null;
            for (var type = owner.GetType(); type != null && type != typeof(object); type = type.BaseType) {
                var field = type.GetField(name, BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic);
                if (field != null) return field.GetValue(owner);
            }
            return null;
        }
        static int FemaleSeatId(GameplayManager gm) {
            for (var type = gm.GetType(); type != null && type != typeof(object); type = type.BaseType) {
                var method = type.GetMethod("ResolveSeatIds", BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic);
                if (method == null) continue;
                var args = new object[] { 0, 0 };
                try { method.Invoke(gm, args); } catch { return -1; }
                return args[1] is int id ? id : -1;
            }
            return -1;
        }

        void EnableTwoWayVisuals(bool cloneIsMarcus)
        {
            if (primary == null || clone == null) return;
            primaryVisual = primary.GetComponent<PlayerVisual>();
            cloneVisual = clone.GetComponent<PlayerVisual>();
            if (primaryVisual == null || cloneVisual == null)
            {
                Logger.LogWarning("Two-way visibility unavailable: PlayerVisual missing on an actor.");
                return;
            }
            RevealBody(primaryVisual, !cloneIsMarcus);
            RevealBody(cloneVisual, cloneIsMarcus);
            // The owner branch never subscribes the visual to pose/movement events, so the body would
            // stand frozen. Wire the same handlers the remote-player branch uses.
            Wire(primaryVisual, primary);
            Wire(cloneVisual, clone);
            primaryRenderers = BodyRenderers(primaryVisual);
            cloneRenderers = BodyRenderers(cloneVisual);
            visualsOn = true;
            Camera.onPreCull -= OnPreCull;
            Camera.onPreCull += OnPreCull;
            Logger.LogInfo("Two-way body visibility enabled; each view excludes its own body.");
        }
        void RestoreViewport() {
            if (!rectLeased) return;
            if (mainCamera != null) mainCamera.rect = savedRect;
            if (secondCamera != null) secondCamera.rect = savedRect;
            rectLeased = false; splitActive = false;
        }
        void DisableTwoWayVisuals()
        {
            RestoreViewport();
            if (unwire.Count > 0)
            {
                for (int i = unwire.Count - 1; i >= 0; i--) { try { unwire[i](); } catch { } }
                unwire.Clear();
            }
            if (!visualsOn) return;
            visualsOn = false;
            Camera.onPreCull -= OnPreCull;
            SetRenderers(primaryRenderers, true);
            SetRenderers(cloneRenderers, true);
            primaryRenderers = null; cloneRenderers = null;
            primaryVisual = null; cloneVisual = null;
            Logger.LogInfo("Two-way body visibility restored to stock state.");
        }
        void Wire(PlayerVisual visual, FirstPersonController controller)
        {
            if (visual == null || controller == null) return;
            var handler = controller.GetComponent<InteractionHandler>();
            int ok = 0;
            if (Subscribe(controller, "StateChanged", visual, "OnPlayerStateChanged")) ok++;
            if (Subscribe(controller, "OnSittingChanged", visual, "OnPlayerSittingChanged")) ok++;
            if (handler != null && Subscribe(handler, "InteractableAction", visual, "ItemPick_InteractableChanged")) ok++;
            Logger.LogInfo("Visual wiring for " + controller.name + ": " + ok + "/3 pose events subscribed.");
        }
        bool Subscribe(object source, string eventName, object target, string methodName)
        {
            if (source == null || target == null) return false;
            var ev = source.GetType().GetEvent(eventName, BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic);
            if (ev == null || ev.EventHandlerType == null) return false;
            var method = target.GetType().GetMethod(methodName, BindingFlags.Instance | BindingFlags.NonPublic);
            if (method == null) return false;
            Delegate handler;
            try { handler = Delegate.CreateDelegate(ev.EventHandlerType, target, method); }
            catch { return false; }
            try { ev.AddEventHandler(source, handler); }
            catch { return false; }
            unwire.Add(() => { try { ev.RemoveEventHandler(source, handler); } catch { } });
            return true;
        }

        void OnPreCull(Camera camera)
        {
            if (!visualsOn || camera == null) return;
            if (ReferenceEquals(camera, mainCamera))
            {
                SetRenderers(primaryRenderers, false);
                SetRenderers(cloneRenderers, true);
            }
            else if (ReferenceEquals(camera, secondCamera))
            {
                SetRenderers(primaryRenderers, true);
                SetRenderers(cloneRenderers, false);
            }
        }

        void Spawn(NetworkManager nm, GameplayManager gm, FirstPersonController player, bool marcus) {
            state = State.Preparing; attempted = epoch; primary = player; boundGame = gm; boundNet = nm; oppositeIsMarcus = marcus;
            var previousActor = FirstPersonController.localPlayer;
            var cursorLock = Cursor.lockState; bool cursorVisible = Cursor.visible;
            try {
                Preflight();
                var prefab = (Transform)prefabField.GetValue(gm);
                // Stock co-op starts Tessa seated in the backyard chair (GameplayManagerSuburb calls
                // backyardSeat.Interacted for her), not on the street spawn marker.
                var pose = !marcus ? FieldTransform(gm, "backyardSeat") : null;
                if (pose == null) pose = (Transform)(marcus ? spawnMarcus : spawnTessa).GetValue(gm);
                Logger.LogInfo("Secondary spawn pose: " + (pose == null ? "<none>" : pose.name + " " + pose.position.ToString("F2")));
                if (prefab == null || !prefab.gameObject.activeSelf || pose == null || pose.gameObject.scene != gm.gameObject.scene ||
                    previousActor != player || !CanRender(player.playerCamera) || player.playerCamera.rect != Full || !ReferenceEquals(ReadRole(gm, marcus), null))
                    throw new InvalidOperationException("Prefab, spawn point, full-screen camera or unused role slot not eligible.");
                staging = new GameObject("ScratchCreek_Secondary_Staging"); staging.SetActive(false);
                root = Instantiate(prefab, pose.position, pose.rotation, staging.transform);
                clone = root.GetComponent<FirstPersonController>(); cloneHandler = root.GetComponent<InteractionHandler>(); ownedNet = root.GetComponent<NetworkObject>();
                if (clone == null || cloneHandler == null || ownedNet == null || root.GetComponentsInChildren<NetworkObject>(true).Length != 1)
                    throw new InvalidOperationException("Unexpected prefab structure or Awake ran before isolation could be installed.");
                cloneHandler.enabled = secondInteractions == null || secondInteractions.Value;
                IsolateServices();
                foreach (var listener in root.GetComponentsInChildren<AudioListener>(true)) listener.enabled = false;
                root.name = marcus ? "Marcus" : "Tessa";
                root.SetParent(null, true);
                DetachInput(clone);
                ownedNet.SpawnWithOwnership(nm.LocalClientId, destroyWithScene: true);
                mainCamera = player.playerCamera; secondCamera = clone.playerCamera;
                if (!ownedNet.IsSpawned || !ownedNet.IsOwner || ownedNet.IsPlayerObject ||
                    !ReadyCameras() || mainCamera.rect != Full || secondCamera.rect != Full ||
                    ResolvePrimary(SceneManager.GetActiveScene(), nm, gm, true) != player ||
                    !RigPolicy.MayBind(state, attempted, epoch, armed.Value, !ReferenceEquals(ReadRole(gm, marcus), null)))
                    throw new InvalidOperationException("Spawn did not preserve the primary or produced an incompatible secondary camera.");
                clone.PositionPlayer(pose);
                SetRole(gm, marcus, root);
                clone.upperLookLimit = Mathf.Max(clone.upperLookLimit, 80f);
                clone.lowerLookLimit = Mathf.Max(clone.lowerLookLimit, 80f);
                EnableTwoWayVisuals(marcus);
                savedRect = mainCamera.rect; rectLeased = true; splitActive = true; mainCamera.rect = Left; secondCamera.rect = Right;
                state = State.Live;
                Logger.LogInfo("Local secondary rig bound to " + root.name + "; two camera rects assigned. Interactions/progression not supported.");
            } catch (Exception ex) {
                Logger.LogWarning("Local secondary rig did not activate: " + ex.Message);
                state = State.Removing; Remove();
            } finally {
                if (clone != null && FirstPersonController.localPlayer == clone && previousActor != null) FirstPersonController.localPlayer = previousActor;
                if (Cursor.lockState == CursorLockMode.Locked && !Cursor.visible) { Cursor.lockState = cursorLock; Cursor.visible = cursorVisible; }
                if (staging != null) Destroy(staging);
                staging = null;
            }
        }
        void Remove() {
            DisableTwoWayVisuals();
            if (rectLeased && mainCamera != null && mainCamera.rect == Left) mainCamera.rect = savedRect;
            rectLeased = false;
            if (secondCamera != null) secondCamera.enabled = false;
            if (boundGame != null && !ReferenceEquals(root, null) && ReferenceEquals(ReadRole(boundGame, oppositeIsMarcus), root)) SetRole(boundGame, oppositeIsMarcus, null);
            if (clone != null && FirstPersonController.localPlayer == clone && primary != null) FirstPersonController.localPlayer = primary;
            try {
                DetachInput(clone);
                if (ownedNet != null && ownedNet.IsSpawned) {
                    var nm = NetworkManager.Singleton;
                    if (nm == null || nm != boundNet || !nm.IsServer) return;
                    ownedNet.Despawn(true);
                } else if (root != null) Destroy(root.gameObject);
            } catch (Exception ex) {
                if (!scopeWarned) Logger.LogWarning("Secondary removal pending: " + ex.Message);
                scopeWarned = true; return;
            }
            root = null; clone = null; cloneHandler = null; ownedNet = null; boundGame = null; boundNet = null; primary = null; mainCamera = null; secondCamera = null;
            state = State.Spent;
        }
        void OnDisable() {
            DisableTwoWayVisuals();
            if (state == State.Live || state == State.Preparing || state == State.Removing) { state = State.Removing; Remove(); }
            if (active == this) active = null;
            if (hooks != null) { hooks.UnpatchSelf(); hooks = null; }
        }
    }
}
