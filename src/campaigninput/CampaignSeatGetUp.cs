using System.Reflection;
using HarmonyLib;
using UnityEngine;

namespace ScratchCreek.LocalCoop {
    // Every seat subscribes its get-up to the stock Jump action, which in split is the FIRST seat's input. With both
    // players seated (hiding spots, car, ...) the first player's get-up button stood the partner up too. The second
    // seat stands up through its own button (SeatAction), so the stock handler may only move the first seat's actor.
    public sealed partial class CampaignInputBridge {
        static readonly FieldInfo SeatSitterField = AccessTools.Field(typeof(InteractableSeat), "sittingInteractionHandler");

        void BindSeatGetUp(Harmony hooks, BindingFlags flags) {
            int n = 0;
            foreach (var t in new[] { typeof(InteractableSeat), typeof(Bathtub) }) {
                var m = AccessTools.DeclaredMethod(t, "GameInput_OnGetUp", System.Type.EmptyTypes);
                if (m == null) { gateNotes.Add("seat get-up: " + t.Name + ".GameInput_OnGetUp missing"); continue; }
                hooks.Patch(m, prefix: new HarmonyMethod(typeof(CampaignInputBridge).GetMethod(nameof(SeatGetUpInputPrefix), flags))); n++;
            }
            // Car seats: the "get up" line follows the seat's door. Opening fires inside the opener's scope, but the
            // close event comes from the door tween's OnComplete (no scope), so a second-seat passenger kept a stale
            // "get up" on its half while the first seat's line was cleared instead. Run it as the seat's sitter.
            var doorChanged = AccessTools.DeclaredMethod(typeof(CarInteractableSeat), "SeatDoor_OnDoorStateChanged", new[] { typeof(object), typeof(bool) });
            if (doorChanged != null) {
                hooks.Patch(doorChanged,
                    prefix: new HarmonyMethod(typeof(CampaignInputBridge).GetMethod(nameof(CarSeatDoorScopePrefix), flags)),
                    finalizer: new HarmonyMethod(typeof(CampaignInputBridge).GetMethod(nameof(CarSeatDoorScopeFinalizer), flags)));
                n++;
            } else gateNotes.Add("seat get-up: CarInteractableSeat.SeatDoor_OnDoorStateChanged missing");
            Logger.LogInfo("Seat get-up per seat ready (" + n + " hooks).");
        }

        static void CarSeatDoorScopePrefix(CarInteractableSeat __instance, out bool __state) {
            __state = false;
            if (!SplitView.Present || InSecondaryScope || SeatSitterField == null || __instance == null) return;
            var sitter = SeatSitterField.GetValue(__instance) as InteractionHandler;
            if (sitter == null) return;
            var second = SecondaryActor(GameplayManager.Instance);
            if (second == null || !ReferenceEquals(sitter.transform, second)) return;
            EnterSecondaryScope();
            __state = true;
        }

        static void CarSeatDoorScopeFinalizer(bool __state) {
            if (__state) ExitSecondaryScope();
        }

        static bool SeatGetUpInputPrefix(InteractableSeat __instance) {
            if (!SplitView.Present || InSecondaryScope || SeatSitterField == null || __instance == null) return true;
            var sitter = SeatSitterField.GetValue(__instance) as InteractionHandler;
            if (sitter == null) return true;
            var second = SecondaryActor(GameplayManager.Instance);
            if (second == null || !ReferenceEquals(sitter.transform, second)) return true;
            return false;
        }
    }
}
