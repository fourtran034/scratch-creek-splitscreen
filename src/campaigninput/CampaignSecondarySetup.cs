using System;
using System.Collections.Generic;
using System.Reflection;
using Unity.Netcode;
using UnityEngine;
using UnityEngine.SceneManagement;

namespace ScratchCreek.LocalCoop {
    // Chapter SetupPlayers only initialises the connected client. The clone never receives its role
    // block: MSG type, bed assignment, flashlight/suitcase, nav target, trigger subscriptions. Run
    // the chapter's own SetupPlayers a second time against a temporary clientId 1 whose player is
    // the clone, then put NGO's client tables back the way they were.
    public sealed partial class CampaignInputBridge {
        static readonly MethodInfo SetPlayerSpawnPositionMethod = typeof(GameplayManager)
            .GetMethod("SetPlayerSpawnPosition", BindingFlags.Instance | BindingFlags.NonPublic | BindingFlags.Public);
        static readonly FieldInfo ConnectionManagerField = typeof(NetworkManager).GetField("ConnectionManager", BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic);
        static readonly MethodInfo LocalClientIdGetter = typeof(NetworkManager).GetProperty("LocalClientId", BindingFlags.Instance | BindingFlags.Public).GetGetMethod();
        static readonly FieldInfo ClientIdField = typeof(NetworkClient).GetField("ClientId", BindingFlags.Instance | BindingFlags.NonPublic | BindingFlags.Public);
        static readonly FieldInfo PlayerObjectField = typeof(NetworkClient).GetField("PlayerObject", BindingFlags.Instance | BindingFlags.NonPublic | BindingFlags.Public);
        static readonly FieldInfo ConnectedClientsField = typeof(NetworkConnectionManager).GetField("ConnectedClients", BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic);
        static readonly FieldInfo ConnectedClientIdsField = typeof(NetworkConnectionManager).GetField("ConnectedClientIds", BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic);
        static readonly FieldInfo ConnectedClientsListField = typeof(NetworkConnectionManager).GetField("ConnectedClientsList", BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic);
        static readonly PropertyInfo IsConnectedProperty = typeof(NetworkClient).GetProperty("IsConnected", BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic);
        static readonly PropertyInfo IsClientProperty = typeof(NetworkClient).GetProperty("IsClient", BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic);
        static readonly PropertyInfo IsApprovedProperty = typeof(NetworkClient).GetProperty("IsApproved", BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic);

        internal static bool SecondarySetupActive;
        bool[] secondarySetupConfigured = new bool[0];
        int secondarySetupHandle = int.MinValue;
        string secondarySetupScene;
        float secondarySetupAt;
        bool secondarySetupDone;

        static bool LocalClientIdOverridePrefix(ref ulong __result) {
            if (!SecondarySetupActive) return true;
            __result = SyntheticClientId;
            return false;
        }

        // Stock SetPlayerSpawnPosition always moves localFirstPersonController (Marcus). During the
        // secondary pass the same call must move the clone to the chapter's own spawn marker for the secondary survivor.
        static bool SecondarySpawnPrefix(PlayerData playerData) {
            if (!SecondarySetupActive) return true;
            var gm = GameplayManager.Instance;
            var cloneActor = SecondaryActor(gm);
            var clone = cloneActor == null ? null : cloneActor.GetComponent<FirstPersonController>();
            if (clone == null) return true;
            var field = typeof(GameplayManager).GetField(playerData.survivor == Survivor.Tessa ? "femaleSpawnT" : "maleSpawnT",
                BindingFlags.Instance | BindingFlags.NonPublic | BindingFlags.Public);
            var target = field == null ? null : field.GetValue(gm) as Transform;
            if (target != null) clone.PositionPlayer(target);
            return false;
        }

        // Called from UpdateSplitView once per scene after both actors exist.
        void UpdateSecondarySetup(bool actors) {
            if (!actors) return;
            var scene = StoryScene();
            if (scene.name == "MainMenu") return;
            if (secondarySetupDone && secondarySetupHandle == scene.handle) return;
            if (secondarySetupHandle != scene.handle) {
                secondarySetupHandle = scene.handle;
                secondarySetupScene = scene.name;
                secondarySetupDone = false;
                secondarySetupAt = Time.realtimeSinceStartup + 1.5f;
            }
            if (Time.realtimeSinceStartup < secondarySetupAt) return;
            secondarySetupDone = true;
            RunSecondarySetup();
        }

        void RunSecondarySetup() {
            var gm = GameplayManager.Instance;
            var nm = NetworkManager.Singleton;
            if (gm == null || nm == null) { secondarySetupDone = false; return; }
            CacheSecondaryRecord();
            var cloneActor = SecondaryActor(gm);
            if (cloneActor == null || !IsPlayableSurvivor(secondaryRecord.survivor)) { secondarySetupDone = false; return; }
            var cloneHandler = cloneActor.GetComponent<InteractionHandler>();
            if (SceneManager.GetActiveScene().name == "Suburb") {
                var seatField = gm.GetType().GetField("backyardSeat", BindingFlags.Instance | BindingFlags.NonPublic | BindingFlags.Public);
                var seat = seatField == null ? null : seatField.GetValue(gm) as InteractableSeat;
                if (seat != null && cloneHandler != null && !seat.IsSeatUsed()) {
                    EnterSecondaryScope();
                    try { seat.Interacted(cloneHandler); }
                    finally { ExitSecondaryScope(); }
                    Logger.LogInfo("Secondary seated on the stock backyard chair.");
                }
                return;
            }
            var connectionManager = ConnectionManagerField == null ? null : ConnectionManagerField.GetValue(nm) as NetworkConnectionManager;
            if (connectionManager == null) { secondarySetupDone = false; return; }
            var dictionary = ConnectedClientsField == null ? null : ConnectedClientsField.GetValue(connectionManager) as Dictionary<ulong, NetworkClient>;
            var ids = ConnectedClientIdsField == null ? null : ConnectedClientIdsField.GetValue(connectionManager) as List<ulong>;
            var list = ConnectedClientsListField == null ? null : ConnectedClientsListField.GetValue(connectionManager) as List<NetworkClient>;
            if (dictionary == null || ids == null || list == null) { secondarySetupDone = false; return; }
            if (dictionary.ContainsKey(SyntheticClientId)) return;

            // Everything that touches the shared NGO tables (and the identity scope) lives inside the try, so a
            // throw halfway cannot leave client 1 registered: IsLocalOnly would then fail forever
            // ("host/not-single-local") and the whole bridge would go silent.
            var client = new NetworkClient();
            bool entered = false;
            var wasActive = SecondarySetupActive;
            var wasSuppressed = suppressSecondaryFrame;
            try {
                ClientIdField?.SetValue(client, (ulong)SyntheticClientId);
                PlayerObjectField?.SetValue(client, cloneActor.GetComponent<NetworkObject>());
                IsConnectedProperty?.SetValue(client, true);
                IsClientProperty?.SetValue(client, true);
                IsApprovedProperty?.SetValue(client, true);
                dictionary[SyntheticClientId] = client;
                ids.Add(SyntheticClientId);
                list.Add(client);
                suppressSecondaryFrame = true;
                EnterSecondaryScope(); entered = true;
                SecondarySetupActive = true;
                gm.SetupPlayers();
                Logger.LogInfo("Secondary role setup ran through " + ScopeName(gm) + ".");
                ApplyChapterSecondaryEffects(gm, cloneActor);
            } catch (Exception ex) {
                Logger.LogWarning("Secondary role setup failed in " + ScopeName(gm) + ": " + ex.Message);
            } finally {
                SecondarySetupActive = wasActive;
                suppressSecondaryFrame = wasSuppressed;
                if (entered) ExitSecondaryScope();
                RestoreNativeMessageType();
                dictionary.Remove(SyntheticClientId);
                ids.Remove(SyntheticClientId);
                list.Remove(client);
            }
        }

        // The chapter's SetupPlayers calls MSGController.SetPlayerType(survivor) for the client it treats as local, which in
        // the secondary pass is the secondary seat; put the native survivor back so the shared phone UI keeps its owner.
        static void RestoreNativeMessageType() {
            try {
                var msg = MSGController.Instance;
                var native = OppositeSurvivor(secondaryRecord.survivor);
                if (msg != null && IsPlayableSurvivor(native)) msg.SetPlayerType(native);
            } catch (Exception ex) { self?.WarnOnce("Native message type restore failed: " + ex.Message); }
        }

        // PlayerSetupComplete of the dark parsonage slows the local player and enables two camera filters on the camera it
        // read from InteractionHandler.Instance. The secondary pass leaves the native camera as it was, so apply the same
        // to the secondary actor explicitly.
        static void ApplyChapterSecondaryEffects(GameplayManager gm, Transform actor) {
            if (!(gm is GameplayManagerParsonageDark) || actor == null) return;
            var fpc = actor.GetComponent<FirstPersonController>();
            if (fpc == null) return;
            fpc.SetSlowMoveSpeed();
            // The filter-pack components live in a different assembly than the game's own scripts; match them by type name.
            int enabled = 0;
            var camera = fpc.playerCamera;
            if (camera != null) {
                foreach (var behaviour in camera.GetComponents<Behaviour>()) {
                    if (behaviour == null) continue;
                    var name = behaviour.GetType().Name;
                    if (name != "CameraFilterPack_Blur_BlurHole" && name != "CameraFilterPack_Distortion_Dream2") continue;
                    behaviour.enabled = true;
                    enabled++;
                }
            }
            if (enabled < 2) self?.WarnOnce("Secondary camera has " + enabled + " of 2 dark-parsonage filters.");
        }

        static string ScopeName(GameplayManager gm) => SceneManager.GetActiveScene().name + " (" + gm.GetType().Name + ")";
    }
}
