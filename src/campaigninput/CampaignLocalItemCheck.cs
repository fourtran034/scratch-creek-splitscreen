using System.Collections;
using System.Reflection;
using HarmonyLib;
using Unity.Netcode;
using UnityEngine;

namespace ScratchCreek.LocalCoop {
    // Suburb loading-up: the stock game re-checks "is everything in the trailer?" from the *remote copy* of the
    // thrower's PlayerVisual (PlayerVisual.ItemPick_InteractableChanged returns early for the owner, so only the other
    // machine runs ClearCurrentItem -> TrailerNetworked.ItemThrown). In local split both players are owned by this
    // machine, so nobody ever ran the check and the trailer never counted as packed. Run the same delayed check here
    // when an owned visual lets go of something during a split.
    public sealed partial class CampaignInputBridge {
        static float lastLocalItemCheckAt = -10f;

        void BindLocalItemCheck(Harmony hooks, BindingFlags flags) {
            var m = AccessTools.DeclaredMethod(typeof(PlayerVisual), "ItemPick_InteractableChanged");
            if (m == null) { gateNotes.Add("local item check: PlayerVisual.ItemPick_InteractableChanged missing"); return; }
            hooks.Patch(m, postfix: new HarmonyMethod(typeof(CampaignInputBridge).GetMethod(nameof(LocalItemReleasePostfix), flags)));
        }

        static void LocalItemReleasePostfix(PlayerVisual __instance, InteractionHandler.InteractableActionEventArgs e) {
            if (!SplitView.Active || __instance == null || !__instance.IsOwner) return;
            if (!(Core.Types.NetStatic<GameplayManager>.instance is GameplayManagerSuburb)) return;
            if (e != null && e.interactableRef.TryGet(out NetworkObject picked) && picked != null) return; // a pick-up, not a release
            __instance.StartCoroutine(LocalItemThrownCheck());
        }

        // Same 2 s settle time as PlayerVisual.ClearCurrentItem; one check per settle window is enough.
        static IEnumerator LocalItemThrownCheck() {
            yield return new WaitForSeconds(2f);
            if (Time.time - lastLocalItemCheckAt < 0.5f) yield break;
            lastLocalItemCheckAt = Time.time;
            var gm = Core.Types.NetStatic<GameplayManager>.instance as GameplayManagerSuburb;
            if (gm == null || gm.GetTrailerNetworked == null) yield break;
            gm.GetTrailerNetworked.ItemThrown();
            self?.Logger.LogInfo("Local item check: trailer contents re-checked after a release.");
        }
    }
}
