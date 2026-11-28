using System;
using System.Reflection;
using HarmonyLib;
using UnityEngine;

namespace ScratchCreek.LocalCoop {
    // The secondary SetupPlayers pass (CampaignSecondarySetup) runs the chapter's whole SetupPlayers again under the
    // synthetic client id 1. Chapters with road traffic (Interstate, ScratchCreek, Parsonage) call SpawnCars() at the end
    // of it: that started a second traffic spawner coroutine and spawned a second batch of initial cars while
    // NetworkManager.LocalClientId read 1, so their NetworkTransforms decided they had no authority and froze in place,
    // blocking the lanes forever. Traffic belongs to the scene, not to a seat, so the secondary pass never spawns it.
    public sealed partial class CampaignInputBridge {
        void BindTrafficOnce(Harmony hooks, BindingFlags flags) {
            int patched = 0;
            foreach (var type in new[] { typeof(GameplayManagerInterstate), typeof(GameplayManagerScratchCreek), typeof(GameplayManagerParsonage), typeof(GameplayManagerSuburb) }) {
                var m = AccessTools.DeclaredMethod(type, "SpawnCars", Type.EmptyTypes);
                if (m == null) continue;
                hooks.Patch(m, prefix: new HarmonyMethod(typeof(CampaignInputBridge).GetMethod(nameof(SpawnCarsPrefix), flags)));
                patched++;
            }
            if (patched == 0) gateNotes.Add("traffic once: no SpawnCars found");
        }

        static bool SpawnCarsPrefix(object __instance) {
            if (!SecondarySetupActive) return true;
            self?.Logger.LogInfo("Traffic already spawned by the chapter; secondary setup pass skips SpawnCars (" + __instance.GetType().Name + ").");
            return false;
        }
    }
}
