using System;
using System.Reflection;
using HarmonyLib;
using UnityEngine;

namespace ScratchCreek.LocalCoop {
    // PlayersBoundsChecker.IsAnyPlayerInside(out islocalPlayer) tells the caller whether the survivor that entered is the
    // one playing on this machine; story steps use it so only that machine fires the step (e.g. "someone entered the room
    // after the scare" -> next conversation). In local split-screen both survivors play on this machine, so a second-seat
    // survivor inside counts as local too. Still one machine, so the step fires once.
    //
    // Two chapter-5 room steps were really "the survivor whose flag it is entered the room" (stock: the flag is set only on
    // that survivor's machine, and islocalPlayer is true only for that survivor). With the widened islocalPlayer they fired
    // as soon as the OTHER survivor stepped into the room: "Tessa back after the scare" fired by Marcus already in the room
    // -> the room door wall went BlockBoth with Tessa still in the corridor (she could not reach her bed). The prefixes
    // below keep the stock meaning: Tessa must be inside for the first step, Marcus for the second.
    public sealed partial class CampaignInputBridge {
        static readonly FieldInfo ParsonageRoomBounds = AccessTools.Field(typeof(GameplayManagerParsonage), "roomPlayersBoundsChecker");

        void BindLocalBounds(Harmony hooks, BindingFlags flags) {
            var m = AccessTools.DeclaredMethod(typeof(PlayersBoundsChecker), "IsAnyPlayerInside", new[] { typeof(bool).MakeByRefType() });
            if (m == null) { gateNotes.Add("local bounds: PlayersBoundsChecker.IsAnyPlayerInside missing"); return; }
            hooks.Patch(m, postfix: new HarmonyMethod(typeof(CampaignInputBridge).GetMethod(nameof(AnyPlayerInsidePostfix), flags)));
            var julia = AccessTools.DeclaredMethod(typeof(GameplayManagerParsonage), "OnAnyPlayerEnteredRoomAfterJuliaJumpscare");
            if (julia != null) hooks.Patch(julia, prefix: new HarmonyMethod(typeof(CampaignInputBridge).GetMethod(nameof(RoomAfterJuliaPrefix), flags)));
            else gateNotes.Add("local bounds: OnAnyPlayerEnteredRoomAfterJuliaJumpscare missing");
            var bobby = AccessTools.DeclaredMethod(typeof(GameplayManagerParsonage), "OnAnyPlayerEnteredRoomAfterBobbyJumpscare");
            if (bobby != null) hooks.Patch(bobby, prefix: new HarmonyMethod(typeof(CampaignInputBridge).GetMethod(nameof(RoomAfterBobbyPrefix), flags)));
            else gateNotes.Add("local bounds: OnAnyPlayerEnteredRoomAfterBobbyJumpscare missing");
        }

        static void AnyPlayerInsidePostfix(bool __result, ref bool islocalPlayer) {
            if (!__result || islocalPlayer || !SplitView.Present || !IsPlayableSurvivor(secondaryRecord.survivor)) return;
            islocalPlayer = true;
        }

        static bool RoomStepSurvivorInside(GameplayManagerParsonage gm, bool tessa) {
            if (gm == null || !SplitView.Present || !IsPlayableSurvivor(secondaryRecord.survivor)) return true;
            try {
                var bounds = ParsonageRoomBounds?.GetValue(gm) as PlayersBoundsChecker;
                if (bounds == null) return true;
                Transform who = tessa ? gm.tessaTransfrom : gm.marcusTransfrom;
                if (who == null) return true;
                return bounds.IsPlayerInside(who);
            } catch (Exception ex) { self?.WarnOnce("room step survivor check failed: " + ex.Message); return true; }
        }

        static bool RoomAfterJuliaPrefix(GameplayManagerParsonage __instance) { return RoomStepSurvivorInside(__instance, true); }
        static bool RoomAfterBobbyPrefix(GameplayManagerParsonage __instance) { return RoomStepSurvivorInside(__instance, false); }
    }
}
