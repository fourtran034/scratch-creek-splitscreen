using System;
using System.Reflection;
using HarmonyLib;

namespace ScratchCreek.LocalCoop {
    // Seat code identifies the sitter by OwnerClientId, which is 0 for both local actors. During a
    // split, map the clone's seat traffic to the synthetic secondary client so car gates, seat metadata
    // (CarSeatManager) and the "both in car" checks see both survivors separately.
    public sealed partial class CampaignInputBridge {
        static readonly MethodInfo SetSittingClientRpcMethod =
            AccessTools.DeclaredMethod(typeof(FirstPersonController), "SetSittingClientRpc", new[] { typeof(bool), typeof(Unity.Netcode.NetworkObjectReference) });
        static readonly MethodInfo SetSurvivorSittingMethod =
            AccessTools.DeclaredMethod(typeof(GameplayManager), "SetSurvivorSitting", new[] { typeof(ulong), typeof(bool) });
        static readonly MethodInfo SittingSurvivorFromHandlerMethod =
            AccessTools.DeclaredMethod(typeof(CarInteractableSeat), "SetSittingSurvivorFromIHandler", new[] { typeof(InteractionHandler) });
        static readonly MethodInfo SetSittingSurvivorRpcMethod =
            AccessTools.DeclaredMethod(typeof(CarInteractableSeat), "SetSittingSurvivorServerRpc", new[] { typeof(int) });
        static readonly MethodInfo SeatInteractedMethod =
            AccessTools.DeclaredMethod(typeof(InteractableSeat), "Interacted", new[] { typeof(InteractionHandler) });
        static FirstPersonController sittingCaller;

        void BindSeatIdentity(Harmony hooks, BindingFlags flags) {
            if (SeatInteractedMethod != null)
                hooks.Patch(SeatInteractedMethod, prefix: new HarmonyMethod(typeof(CampaignInputBridge).GetMethod(nameof(SecondarySeatHandlerPrefix), flags)));
            if (SetSittingClientRpcMethod != null) {
                hooks.Patch(SetSittingClientRpcMethod,
                    prefix: new HarmonyMethod(typeof(CampaignInputBridge).GetMethod(nameof(SittingCallerPrefix), flags)),
                    finalizer: new HarmonyMethod(typeof(CampaignInputBridge).GetMethod(nameof(SittingCallerFinalizer), flags)));
            }
            if (SetSurvivorSittingMethod != null)
                hooks.Patch(SetSurvivorSittingMethod, prefix: new HarmonyMethod(typeof(CampaignInputBridge).GetMethod(nameof(SurvivorSittingPrefix), flags)));
            if (SittingSurvivorFromHandlerMethod != null)
                hooks.Patch(SittingSurvivorFromHandlerMethod, prefix: new HarmonyMethod(typeof(CampaignInputBridge).GetMethod(nameof(SittingSurvivorFromHandlerPrefix), flags)));
        }

        // Saved/restored per call through __state and a finalizer: a postfix is skipped when the RPC
        // body throws (leaving a stale caller that re-routes the next unrelated seat call to client 1),
        // and a nested call must put the outer caller back instead of clearing it.
        static void SittingCallerPrefix(FirstPersonController __instance, ref FirstPersonController __state) { __state = sittingCaller; sittingCaller = __instance; }
        static Exception SittingCallerFinalizer(FirstPersonController __state, Exception __exception) { sittingCaller = __state; return __exception; }

        // Chapter setup always passes InteractionHandler.Instance. During the secondary pass that
        // must become the clone's handler, otherwise Marcus is seated twice and the clone stays up.
        static void SecondarySeatHandlerPrefix(ref InteractionHandler __0) {
            var gm = GameplayManager.Instance;
            var actor = SecondaryActor(gm);
            if (!SecondarySetupActive || actor == null) return;
            var clone = actor.GetComponent<InteractionHandler>();
            if (clone != null) __0 = clone;
        }

        static bool SurvivorSittingPrefix(ref ulong clientId) {
            var gm = GameplayManager.Instance;
            if (SplitView.Present && clientId == 0 && sittingCaller != null && gm != null && sittingCaller.transform == SecondaryActor(gm)) clientId = SyntheticClientId;
            return true;
        }

        // The stock method asks GetPlayerData(OwnerClientId) and therefore always says Marcus.
        // Use the handler's own actor instead.
        static bool SittingSurvivorFromHandlerPrefix(CarInteractableSeat __instance, InteractionHandler iHandler) {
            if (!SplitView.Present || iHandler == null) return true;
            var gm = GameplayManager.Instance;
            var fpc = iHandler.GetComponent<FirstPersonController>();
            if (gm == null || fpc == null || SetSittingSurvivorRpcMethod == null) return true;
            var sitter = fpc.transform == SecondaryActor(gm) ? secondaryRecord.survivor : PlayerData.FromClientID(RealLocalClientId(Unity.Netcode.NetworkManager.Singleton)).survivor;
            if (!IsPlayableSurvivor(sitter)) return true;
            int value = SittingCode(sitter);
            SetSittingSurvivorRpcMethod.Invoke(__instance, new object[] { value });
            return false;
        }
    }
}
