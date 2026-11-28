using System;
using System.Reflection;
using BepInEx.Configuration;
using Core.Types;
using HarmonyLib;
using Unity.Netcode;
using UnityEngine;
using UnityEngine.Localization;
using UnityEngine.Localization.Settings;
using UnityEngine.SceneManagement;

namespace ScratchCreek.LocalCoop {
    // Steam build (v24065593): the stock game only starts the NGO host once a second Steam user has
    // joined the lobby (Facepunch.StartNetwork), and only marks the session "connected" in ConnectRpc,
    // which fires when a remote client arrives. For a local split there is no second connection, so:
    //  - "Play with a friend" starts the host on this PC directly and runs the stock ConnectRpc, which
    //    shows the chapter list exactly as after a friend joined;
    //  - choosing a chapter loads SurvivorSelection without waiting for a client selection;
    //  - the ready button accepts one connection (see ReadyCountTranspiler).
    public sealed partial class CampaignInputBridge {
        static readonly MethodInfo InviteFriendMethod = AccessTools.DeclaredMethod(typeof(FTF.UI.Matchmaking), "InviteFriend", Type.EmptyTypes);
        static readonly MethodInfo SelectionsChangedMethod = AccessTools.DeclaredMethod(typeof(FTF.UI.MainMenu), "OnSelectionsChanged", new[] { typeof(global::Scene), typeof(global::Scene) });
        static readonly MethodInfo LoadSurvivorMethod = AccessTools.DeclaredMethod(typeof(FTF.UI.MainMenu), "LoadSurvivorSelectionServerRpc", new[] { typeof(global::Scene) });
        static readonly MethodInfo ShowMenuMethod = AccessTools.DeclaredMethod(typeof(FTF.UI.MainMenu), "ShowMenu", new[] { typeof(FTF.UI.Menu), typeof(bool) });
        static readonly MethodInfo ConnectRpcMethod = AccessTools.DeclaredMethod(typeof(FTF.Netcode.Network), "ConnectRpc", Type.EmptyTypes);
        static readonly FieldInfo HostSelectionField = AccessTools.DeclaredField(typeof(FTF.UI.MainMenu), "hostSelection");
        static bool launchedSoloScene, pendingLocalConnect;
        static float localHostStartedAt;
        ConfigEntry<bool> localFromFriendButton;

        void BindSoloLaunch(Harmony hooks, BindingFlags flags) {
            localFromFriendButton = Config.Bind("CampaignInput", "LocalCoopFromFriendButton", false,
                "The main menu's \"play with a friend\" button starts local split-screen on this PC instead of a Steam invite.");
            if (InviteFriendMethod != null)
                hooks.Patch(InviteFriendMethod, prefix: new HarmonyMethod(typeof(CampaignInputBridge).GetMethod(nameof(InviteFriendPrefix), flags)));
            else gateNotes.Add("solo launch: Matchmaking.InviteFriend missing");
            if (SelectionsChangedMethod != null)
                hooks.Patch(SelectionsChangedMethod, postfix: new HarmonyMethod(typeof(CampaignInputBridge).GetMethod(nameof(SelectionsChangedPostfix), flags)));
            else gateNotes.Add("solo launch: MainMenu.OnSelectionsChanged missing");
            if (ConnectRpcMethod == null) gateNotes.Add("solo launch: Network.ConnectRpc missing");
            var menuStart = AccessTools.DeclaredMethod(typeof(FTF.UI.MainMenu), "Start", Type.EmptyTypes);
            if (menuStart != null) hooks.Patch(menuStart, postfix: new HarmonyMethod(typeof(CampaignInputBridge).GetMethod(nameof(MenuStartPostfix), flags)));
            else gateNotes.Add("split menu: MainMenu.Start missing");
            var avatars = AccessTools.DeclaredMethod(typeof(FTF.UI.MainMenu), "UpdateAvatarImages", Type.EmptyTypes);
            if (avatars != null) hooks.Patch(avatars, postfix: new HarmonyMethod(typeof(CampaignInputBridge).GetMethod(nameof(AvatarsPostfix), flags)));
        }

        // The second local player has no Steam account, so the stock friend avatar would be an empty white
        // square. Hide just that picture; the second player's name stays where the friend's name would be.
        static readonly FieldInfo ClientAvatarField = AccessTools.DeclaredField(typeof(FTF.UI.MainMenu), "clientAvatar");
        static readonly FieldInfo ClientSelectionAvatarField = AccessTools.DeclaredField(typeof(FTF.UI.MainMenu), "clientSelectionAvatar");
        static bool LocalSecondSlot() {
            try { return LocalHostOnly() && PlayerData.GetClient().clientID == (ulong)SyntheticClientId && PlayerData.GetClient().steamID == 0; }
            catch { return false; }
        }
        static void AvatarsPostfix(object __instance) { if (LocalSecondSlot()) HideSecondAvatar(__instance); }
        static void HideSecondAvatar(object menu) {
            if (menu == null) return;
            foreach (var field in new[] { ClientAvatarField, ClientSelectionAvatarField }) {
                var image = field == null ? null : field.GetValue(menu) as UnityEngine.UI.RawImage;
                if (image != null) image.enabled = false;
            }
        }

        static bool LocalHostOnly() {
            var nm = NetworkManager.Singleton;
            return nm != null && nm.IsListening && nm.IsHost && nm.ConnectedClientsIds.Count == 1;
        }

        static bool InviteFriendPrefix() {
            if (self == null || !self.BridgeEnabled || self.localFromFriendButton == null || !self.localFromFriendButton.Value) return true;
            return !StartLocalSplit();
        }

        // Starts the NGO host on this PC and opens the stock chapter list, as if a friend had joined.
        // Returns false when the stock path should run instead.
        static bool StartLocalSplit() {
            if (self == null || !self.BridgeEnabled) return false;
            if (SceneManager.GetActiveScene().name != "MainMenu" || ConnectRpcMethod == null) return false;
            try {
                var nm = FTF.Netcode.Network.manager;
                if (nm == null) return false;
                if (nm.IsListening && !LocalHostOnly()) return false;
                if (!nm.IsListening && !nm.StartHost()) { Debug.LogWarning("[LocalCoop] Local host did not start; falling back to the Steam invite."); return false; }
                pendingLocalConnect = true;
                localSplitHost = true;
                localHostStartedAt = Time.unscaledTime;
                launchedSoloScene = false;
                Debug.Log("[LocalCoop] Local split-screen: host started on this PC.");
                return true;
            } catch (Exception ex) {
                Debug.LogWarning("[LocalCoop] Local host failed: " + ex.Message);
                return false;
            }
        }

        // A real menu entry next to the stock ones: a copy of "Invite a friend" (same font, hover marker,
        // sounds and navigation) that starts local split-screen. The stock buttons keep their stock jobs.
        static readonly FieldInfo FriendPlayField = AccessTools.DeclaredField(typeof(FTF.UI.MainMenu), "friendPlay");
        static readonly FieldInfo PublicPlayField = AccessTools.DeclaredField(typeof(FTF.UI.MainMenu), "publicPlay");
        static void MenuStartPostfix(object __instance) {
            try { AddSplitButton(__instance); }
            catch (Exception ex) { self?.Logger.LogWarning("Split-screen menu entry not added: " + ex.Message); }
        }
        static void AddSplitButton(object menu) {
            var friend = FriendPlayField == null ? null : FriendPlayField.GetValue(menu) as UnityEngine.UI.Button;
            var pub = PublicPlayField == null ? null : PublicPlayField.GetValue(menu) as UnityEngine.UI.Button;
            if (friend == null || friend.transform.parent == null) return;
            if (friend.transform.parent.Find("Split Screen Play") != null) return;
            var copy = UnityEngine.Object.Instantiate(friend.gameObject, friend.transform.parent, false);
            copy.name = "Split Screen Play";
            copy.transform.SetSiblingIndex(friend.transform.GetSiblingIndex() + 1);
            var rect = copy.transform as RectTransform;
            var friendRect = friend.transform as RectTransform;
            var pubRect = pub == null ? null : pub.transform as RectTransform;
            if (rect != null && friendRect != null) {
                var step = pubRect != null ? friendRect.anchoredPosition - pubRect.anchoredPosition : new Vector2(0f, -friendRect.rect.height);
                if (step.sqrMagnitude < 1f) step = new Vector2(0f, -friendRect.rect.height);
                rect.anchoredPosition = friendRect.anchoredPosition + step;
            }
            // Drop the localisation binding of the copied label, otherwise it would read "Invite a friend" again.
            foreach (var behaviour in copy.GetComponentsInChildren<MonoBehaviour>(true))
                if (behaviour != null && behaviour.GetType().Name.IndexOf("Localize", StringComparison.Ordinal) >= 0) UnityEngine.Object.Destroy(behaviour);
            copy.AddComponent<SplitMenuLabel>();
            var button = copy.GetComponent<UnityEngine.UI.Button>();
            button.onClick = new UnityEngine.UI.Button.ButtonClickedEvent();
            button.onClick.AddListener(() => {
                if (!StartLocalSplit()) self?.Logger.LogWarning("Split-screen entry: local host could not start.");
            });
            self?.Logger.LogInfo("Split-screen menu entry added under \"" + friend.name + "\".");
        }

        // Runs the stock ConnectRpc once the host's Network object is spawned. That sets
        // Network.connected and raises Network.Connected, which opens the chapter list.
        void UpdateSoloLaunch() {
            if (!pendingLocalConnect) return;
            var nm = FTF.Netcode.Network.manager;
            if (FTF.Netcode.Network.connected) { pendingLocalConnect = false; return; }
            if (Time.unscaledTime - localHostStartedAt > 15f) { pendingLocalConnect = false; Logger.LogWarning("Local host: Network object never spawned."); return; }
            if (nm == null || !nm.IsListening) return;
            var net = NetPersistent<FTF.Netcode.Network>.instance;
            if (net == null || !net.IsSpawned) return;
            pendingLocalConnect = false;
            try {
                ConnectRpcMethod.Invoke(net, null);
                Logger.LogInfo("Local host connected (connected=" + FTF.Netcode.Network.connected + "); chapter select is up.");
                // The lobby's second slot is what the stock menus show as "the friend". Give it the local
                // second player instead of a stale/duplicated host record.
                try { PlayerData.SetClient(new PlayerData(SyntheticClientId, 0, LocalPlayerTwoName())); HideSecondAvatar(NetStatic<FTF.UI.MainMenu>.instance); }
                catch (Exception ex) { Logger.LogWarning("Local second-player record not set: " + ex.Message); }
            } catch (Exception ex) { Logger.LogWarning("Local host ConnectRpc failed: " + ex); }
        }

        // The stock load only happens when host and client selected the same chapter. With one
        // client there is no client selection, so load the host's pick directly.
        static void SelectionsChangedPostfix(object __instance) {
            if (launchedSoloScene || !LocalHostOnly() || HostSelectionField == null || LoadSurvivorMethod == null) return;
            if (SceneManager.GetActiveScene().name != "MainMenu") return;
            var selection = HostSelectionField.GetValue(__instance) as NetworkVariable<global::Scene>;
            if (selection == null || selection.Value == global::Scene.None) return;
            launchedSoloScene = true;
            try { LoadSurvivorMethod.Invoke(__instance, new object[] { selection.Value }); }
            catch (Exception ex) { launchedSoloScene = false; Debug.LogWarning("[LocalCoop] Solo survivor-select load failed: " + ex.Message); }
        }
    }

    sealed class SplitMenuLabel : MonoBehaviour {
        TMPro.TMP_Text[] labels;

        void Awake() { labels = GetComponentsInChildren<TMPro.TMP_Text>(true); }

        void OnEnable() {
            LocalizationSettings.SelectedLocaleChanged += Refresh;
            SetText(CampaignInputBridge.ModText("На одном экране", "Split screen"));
        }

        void OnDisable() { LocalizationSettings.SelectedLocaleChanged -= Refresh; }

        void Refresh(Locale locale) { SetText(CampaignInputBridge.ModText(locale, "На одном экране", "Split screen")); }

        void SetText(string text) {
            foreach (var label in labels)
                if (label != null) label.text = text;
        }
    }
}
