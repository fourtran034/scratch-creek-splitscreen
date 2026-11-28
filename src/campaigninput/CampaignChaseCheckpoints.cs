using System;
using System.Collections;
using System.Reflection;
using HarmonyLib;
using UnityEngine;
using UnityEngine.SceneManagement;

namespace ScratchCreek.LocalCoop {
    // Chase checkpoints (split-screen only, ChaseCheckpoints = true).
    // Chapter 7: stock answers every death with GameplayManagerBillsHouse.Reset() - game state Idle, car and trailer back at
    // the start, both survivors at the start of the chapter. Once both had already hidden in the trailer and Buck went
    // into the house (GameState.BuckInside), a later death (the car part) restarts that stage instead, with the
    // developers' own setup for it (SetupFromBuckInside: Bill and Buck inside, BuckInside, porch triggers off) after the
    // stock reset has run. Deaths before that stage keep the stock restart. Chapter 6 keeps the stock restart (the
    // developers' "Henry in closet" point is already the start of that chase; later chase stages have no stock setup).
    public sealed partial class CampaignInputBridge {
        static BepInEx.Configuration.ConfigEntry<bool> chaseCheckpoints;
        static readonly FieldInfo BhStateField = AccessTools.Field(typeof(GameplayManagerBillsHouse), "currentState");
        static readonly FieldInfo BhTruckField = AccessTools.Field(typeof(GameplayManagerBillsHouse), "buckTruck");
        static readonly FieldInfo BhTestFemaleField = AccessTools.Field(typeof(GameplayManagerBillsHouse), "testFemaleSpawnPoint");
        static readonly FieldInfo BhTestMaleField = AccessTools.Field(typeof(GameplayManagerBillsHouse), "testMaleSpawnPoint");
        static readonly MethodInfo BhSetupFromBuckInside = AccessTools.Method(typeof(GameplayManagerBillsHouse), "SetupFromBuckInside");
        static int chk7Scene = int.MinValue;
        static bool chk7BuckInside;

        struct Chk7State { internal bool Restore; internal bool TruckSaved; internal Vector3 TruckPos; internal Quaternion TruckRot; }

        void BindChaseCheckpoints(Harmony hooks, BindingFlags flags) {
            chaseCheckpoints = Config.Bind("CampaignInput", "ChaseCheckpoints", true,
                "Split-screen: after a death in a later stage of a chase the game restarts that stage (stock methods) instead of the start of the chapter section. false = stock restarts.");
            var setState = AccessTools.DeclaredMethod(typeof(GameplayManagerBillsHouse), "SetGameStateRpc", new[] { typeof(GameState) });
            var reset = AccessTools.DeclaredMethod(typeof(GameplayManagerBillsHouse), "Reset", Type.EmptyTypes);
            if (setState == null || reset == null || BhSetupFromBuckInside == null || BhStateField == null || BhTestFemaleField == null) {
                gateNotes.Add("chase checkpoints: chapter 7 hooks missing (stock restarts kept)");
                return;
            }
            hooks.Patch(setState, postfix: new HarmonyMethod(typeof(CampaignInputBridge).GetMethod(nameof(Chk7StatePostfix), flags)));
            hooks.Patch(reset,
                prefix: new HarmonyMethod(typeof(CampaignInputBridge).GetMethod(nameof(Chk7ResetPrefix), flags)),
                postfix: new HarmonyMethod(typeof(CampaignInputBridge).GetMethod(nameof(Chk7ResetPostfix), flags)));
        }

        static void Chk7Scene() {
            int h = SceneManager.GetActiveScene().handle;
            if (h != chk7Scene) { chk7Scene = h; chk7BuckInside = false; }
        }

        static void Chk7StatePostfix(GameplayManagerBillsHouse __instance) {
            try {
                Chk7Scene();
                if (chk7BuckInside || __instance == null) return;
                if (BhStateField.GetValue(__instance) is GameState s && s == GameState.BuckInside) {
                    chk7BuckInside = true;
                    self?.Logger.LogInfo("Chase checkpoint: chapter 7 stage 'after the trailer' reached.");
                }
            } catch (Exception ex) { self?.WarnOnce("Chase checkpoint state hook failed: " + ex.Message); }
        }

        static void Chk7ResetPrefix(GameplayManagerBillsHouse __instance, out Chk7State __state) {
            __state = default;
            try {
                Chk7Scene();
                if (chaseCheckpoints == null || !chaseCheckpoints.Value || !SplitView.Present || !chk7BuckInside || __instance == null) return;
                __state.Restore = true;
                var truck = BhTruckField?.GetValue(__instance) as Component;
                if (truck != null) { __state.TruckSaved = true; __state.TruckPos = truck.transform.position; __state.TruckRot = truck.transform.rotation; }
            } catch (Exception ex) { self?.WarnOnce("Chase checkpoint (before reset) failed: " + ex.Message); __state.Restore = false; }
        }

        static void Chk7ResetPostfix(GameplayManagerBillsHouse __instance, Chk7State __state) {
            if (!__state.Restore || self == null || __instance == null) return;
            self.StartCoroutine(Chk7Restore(__instance, __state));
        }

        // Runs while the stock respawn keeps the screen black (it fades back in 3 s later). One frame later the rest of
        // Bill's stock reset (warp to the first patrol point, patrol loop) has run, so the stage setup wins over it.
        static IEnumerator Chk7Restore(GameplayManagerBillsHouse gm, Chk7State st) {
            yield return null;
            yield return null;
            if (gm == null || !SplitView.Present) yield break;
            try {
                if (!(BhStateField.GetValue(gm) is GameState s) || s != GameState.Idle) {
                    self?.Logger.LogInfo("Chase checkpoint: chapter 7 state changed during the reset; stock restart kept.");
                    yield break;
                }
                BhSetupFromBuckInside.Invoke(gm, null);
                var tessaPoint = BhTestFemaleField.GetValue(gm) as Transform;
                var tessa = gm.tessaTransfrom != null ? gm.tessaTransfrom.GetComponent<FirstPersonController>() : null;
                if (tessa != null && tessaPoint != null) tessa.PositionPlayer(tessaPoint);
                var truck = BhTruckField?.GetValue(gm) as Component;
                if (truck != null && st.TruckSaved) {
                    truck.gameObject.SetActive(true);
                    truck.transform.SetPositionAndRotation(st.TruckPos, st.TruckRot);
                }
                var marcusPoint = BhTestMaleField?.GetValue(gm) as Transform;
                self?.Logger.LogInfo("Chase checkpoint: chapter 7 restarts after the trailer (stock SetupFromBuckInside), Marcus at " +
                    (marcusPoint != null ? marcusPoint.position.ToString("F1") : "?") + ", Tessa at " + (tessaPoint != null ? tessaPoint.position.ToString("F1") : "?") + ".");
            } catch (Exception ex) { self?.WarnOnce("Chase checkpoint (chapter 7) failed, stock restart kept: " + (ex.InnerException ?? ex).Message); }
        }
    }
}
