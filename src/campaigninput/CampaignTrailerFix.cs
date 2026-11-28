using System;
using System.Reflection;
using HarmonyLib;
using Unity.Netcode;
using UnityEngine;

namespace ScratchCreek.LocalCoop {
    // The chapter's SetupPlayers runs a second time for the second seat (CampaignSecondarySetup). Its tail calls
    // HookTrailerRpc again, and TrailerNetworked.AttachTrailer makes the trailer kinematic 0.1 s later; stock code only
    // frees it again when a driver sits down. If the driver is already seated (native Marcus), the car ends up hitched
    // to a frozen trailer and cannot move. A second attach of an already attached trailer while someone drives is never
    // what the chapter wants, so it is skipped.
    public sealed partial class CampaignInputBridge {
        static readonly FieldInfo TrailerCarField = AccessTools.DeclaredField(typeof(TrailerNetworked), "carController");
        static readonly FieldInfo CarDriverIdField = AccessTools.DeclaredField(typeof(CarControllerNetworked), "currentDriverId");

        void BindTrailerFix(Harmony hooks, BindingFlags flags) {
            var attach = AccessTools.DeclaredMethod(typeof(TrailerNetworked), "AttachTrailer", Type.EmptyTypes);
            if (attach == null || TrailerCarField == null || CarDriverIdField == null) { gateNotes.Add("trailer fix: AttachTrailer/carController/currentDriverId missing"); return; }
            hooks.Patch(attach, prefix: new HarmonyMethod(typeof(CampaignInputBridge).GetMethod(nameof(AttachTrailerPrefix), flags)));
            var inside = AccessTools.DeclaredMethod(typeof(TrailerNetworked), "IsPlayerInsideTrailer", new[] { typeof(Transform) });
            if (inside == null || TrailerItemBoundField == null) gateNotes.Add("trailer fix: IsPlayerInsideTrailer/itemBoundCollider missing");
            else hooks.Patch(inside, postfix: new HarmonyMethod(typeof(CampaignInputBridge).GetMethod(nameof(TrailerInsidePostfix), flags)));
        }

        // Hiding in the trailer counts only while the player's root point is inside the trailer's item box. That box is
        // tight: a survivor crouched by the doors, leaning on a wall or nudged by the other survivor's capsule ends up a
        // few centimetres outside it and is "seen through the wall". Inside the closed trailer the check gets a small
        // tolerance below the box (its bottom face is the floor) and a few centimetres at the walls; never with open doors, never on the roof.
        static readonly FieldInfo TrailerItemBoundField = AccessTools.DeclaredField(typeof(TrailerNetworked), "itemBoundCollider");
        // The box's floor face is the trailer floor itself: a survivor standing or crouching on it sits on the boundary.
        // Walls get only a hand's width (the doors are right at the box's end face), the roof none.
        const float TrailerSideSlack = 0.15f, TrailerFloorSlack = 0.6f, TrailerTopSlack = 0f;
        static bool trailerBoxLogged;
        static float trailerSlackLogAt;
        static void TrailerInsidePostfix(TrailerNetworked __instance, Transform playerT, ref bool __result) {
            try {
                if (__result || __instance == null || playerT == null) return;
                if (!IsLocalOnly(NetworkManager.Singleton) || self == null || !self.BridgeEnabled) return;
                if (!__instance.doorsClosed) return;
                var box = TrailerItemBoundField.GetValue(__instance) as BoxCollider;
                if (box == null) return;
                var ls = box.transform.lossyScale;
                float sx = Mathf.Max(Mathf.Abs(ls.x), 1e-4f), sy = Mathf.Max(Mathf.Abs(ls.y), 1e-4f), sz = Mathf.Max(Mathf.Abs(ls.z), 1e-4f);
                var local = box.transform.InverseTransformPoint(playerT.position) - box.center;
                var half = box.size * 0.5f;
                if (!trailerBoxLogged) {
                    trailerBoxLogged = true;
                    self.Logger.LogInfo("Trailer box: center " + box.bounds.center.ToString("0.00") + " world size " + box.bounds.size.ToString("0.00") + ".");
                }
                bool inside = Mathf.Abs(local.x) <= half.x + TrailerSideSlack / sx && Mathf.Abs(local.z) <= half.z + TrailerSideSlack / sz
                    && local.y >= -half.y - TrailerFloorSlack / sy && local.y <= half.y + TrailerTopSlack / sy;
                if (!inside) return;
                __result = true;
                if (Time.unscaledTime - trailerSlackLogAt > 5f) {
                    trailerSlackLogAt = Time.unscaledTime;
                    self.Logger.LogInfo("Trailer: " + playerT.name + " at " + playerT.position.ToString("0.00") + " is just outside the item box but inside the closed trailer - counted as hidden.");
                }
            } catch (Exception ex) { self?.WarnOnce("Trailer inside check: " + ex.Message); }
        }

        static bool AttachTrailerPrefix(TrailerNetworked __instance) {
            try {
                if (__instance == null || !__instance.IsTrailerAttached()) return true;
                if (!SecondarySetupActive && !IsLocalOnly(NetworkManager.Singleton)) return true;
                var car = TrailerCarField.GetValue(__instance) as CarControllerNetworked;
                var driver = car == null ? null : CarDriverIdField.GetValue(car) as NetworkVariable<ulong>;
                if (driver == null || driver.Value == ulong.MaxValue) return true;
                self?.Logger.LogInfo("Trailer already hitched with a driver seated; repeated attach skipped.");
                return false;
            } catch (Exception ex) { self?.WarnOnce("Trailer fix: " + ex.Message); return true; }
        }
    }
}
