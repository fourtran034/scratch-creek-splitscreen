using System;
using System.Collections.Generic;
using System.Reflection;
using System.Reflection.Emit;
using HarmonyLib;
using Unity.Netcode;
using UnityEngine;

namespace ScratchCreek.LocalCoop {
    // The whole game is written for one connected client plus one remote client. Locally we have a
    // second actor but no second connection, so the game's own two-player bookkeeping has to lie:
    // playerCount, indexed player data and the single-player test-mode shortcuts. All of it is
    // scoped to a live split so menus, solo play and the title screen keep stock answers.
    public sealed partial class CampaignInputBridge {
        const int SyntheticClientId = 1;
        // Gameplay split or the two-seat picker on the selection screen: both answer as two players.
        internal static bool SyntheticSeats => SplitView.Present || SelectionSeats;
        Harmony gateHooks;
        readonly List<string> gateNotes = new List<string>();

        void BindGates() {
            gateHooks = new Harmony("local.scratchcreek.campaigninput.gates");
            PatchGate(OtherDataMethod, nameof(OtherDataPrefix));
            PatchGate(FromClientIdMethod, nameof(GetPlayerDataByClientPrefix));
            PatchGate(PlayersMethod, nameof(PlayersPrefix));
            PatchGate(SurvivorDataMethod, nameof(SurvivorDataPrefix));
            PatchGate(LocalClientIdGetter, nameof(LocalClientIdOverridePrefix));
            PatchGate(SetPlayerSpawnPositionMethod, nameof(SecondarySpawnPrefix));
            PatchReadyGate();
            BindSeatSelect(gateHooks, BindingFlags.Static | BindingFlags.NonPublic);
            BindSoloLaunch(gateHooks, BindingFlags.Static | BindingFlags.NonPublic);
            BindTrailerFix(gateHooks, BindingFlags.Static | BindingFlags.NonPublic);
            BindChapterCarry(gateHooks, BindingFlags.Static | BindingFlags.NonPublic);
            BindLocaleKeep(gateHooks, BindingFlags.Static | BindingFlags.NonPublic);
            BindTrafficOnce(gateHooks, BindingFlags.Static | BindingFlags.NonPublic);
            BindSecondPhone(gateHooks, BindingFlags.Static | BindingFlags.NonPublic);
            BindSeatStory(gateHooks, BindingFlags.Static | BindingFlags.NonPublic);
            BindLocalItemCheck(gateHooks, BindingFlags.Static | BindingFlags.NonPublic);
            BindNativeGlyphs(gateHooks, BindingFlags.Static | BindingFlags.NonPublic);
            BindHalfPlacements(gateHooks, BindingFlags.Static | BindingFlags.NonPublic);
            BindSharedLooks(gateHooks, BindingFlags.Static | BindingFlags.NonPublic);
            BindChaseSpeed(gateHooks, BindingFlags.Static | BindingFlags.NonPublic);
            BindSeatGetUp(gateHooks, BindingFlags.Static | BindingFlags.NonPublic);
            BindSplitAudio(gateHooks, BindingFlags.Static | BindingFlags.NonPublic);
            BindBillZoom(gateHooks, BindingFlags.Static | BindingFlags.NonPublic);
            BindConnorZoom(gateHooks, BindingFlags.Static | BindingFlags.NonPublic);
            BindChaseCheckpoints(gateHooks, BindingFlags.Static | BindingFlags.NonPublic);
            BindHeardSkip(gateHooks, BindingFlags.Static | BindingFlags.NonPublic);
            BindUnstuck(gateHooks, BindingFlags.Static | BindingFlags.NonPublic);
            BindLocalBounds(gateHooks, BindingFlags.Static | BindingFlags.NonPublic);
            BindSplitOptions(gateHooks, BindingFlags.Static | BindingFlags.NonPublic);
            BindCarInput(gateHooks, BindingFlags.Static | BindingFlags.NonPublic);
            BindDuoCarry(gateHooks, BindingFlags.Static | BindingFlags.NonPublic);
            PatchGate(AccessTools.DeclaredMethod(typeof(ParsonageEndPlayersBoundChecker), "IsTestModeSinglePlayer", Type.EmptyTypes), nameof(NotSinglePlayerPrefix));
            PatchGate(AccessTools.DeclaredMethod(typeof(RanFromConnorPlayerBoundsChecker), "IsTestModeSinglePlayer", Type.EmptyTypes), nameof(NotSinglePlayerPrefix));
            PatchGate(AccessTools.DeclaredMethod(typeof(RanFromHenryPlayerBoundsChecker), "IsTestModeSinglePlayer", Type.EmptyTypes), nameof(NotSinglePlayerPrefix));
            PatchGate(AccessTools.DeclaredMethod(typeof(GameplayManagerBillsHouse), "IsTestModeSinglePlayer", Type.EmptyTypes), nameof(NotSinglePlayerPrefix));
            if (gateNotes.Count > 0) Logger.LogWarning("Two-player gate hooks unavailable: " + string.Join(", ", gateNotes));
            else Logger.LogInfo("Two-player gate hooks ready: playerCount/playerData/gate shortcuts.");
        }

        // Steam build (v24065593): two-player bookkeeping is PlayerData.GetHost/GetClient/GetLocal/GetOther/
        // FromClientID/GetPlayers over the lobby's hostData/clientData, plus Survivor.GetPlayerData().
        static readonly MethodInfo OtherDataMethod = AccessTools.DeclaredMethod(typeof(PlayerData), "GetOther", Type.EmptyTypes);
        static readonly MethodInfo FromClientIdMethod = AccessTools.DeclaredMethod(typeof(PlayerData), "FromClientID", new[] { typeof(ulong) });
        static readonly MethodInfo PlayersMethod = AccessTools.DeclaredMethod(typeof(PlayerData), "GetPlayers", Type.EmptyTypes);
        static readonly MethodInfo SurvivorDataMethod = AccessTools.DeclaredMethod(typeof(SurvivorExtensions), "GetPlayerData", new[] { typeof(Survivor) });

        void PatchGate(MethodInfo target, string prefix) {
            if (target == null) { gateNotes.Add(prefix + ": missing"); return; }
            try {
                gateHooks.Patch(target, prefix: new HarmonyMethod(typeof(CampaignInputBridge).GetMethod(prefix, BindingFlags.Static | BindingFlags.NonPublic)));
            } catch (Exception ex) { gateNotes.Add(prefix + ": " + ex.Message); }
        }

        // "The other player": the secondary seat for the native actor, the native seat while the
        // secondary actor's own code runs.
        static bool OtherDataPrefix(ref PlayerData __result) {
            if (!SyntheticSeats || !IsPlayableSurvivor(secondaryRecord.survivor)) return true;
            __result = InSecondaryScope ? PlayerData.GetHost() : secondaryRecord;
            return false;
        }

        static bool PlayersPrefix(ref PlayerData[] __result) {
            if (!SyntheticSeats || !IsPlayableSurvivor(secondaryRecord.survivor)) return true;
            __result = new[] { PlayerData.GetHost(), secondaryRecord };
            return false;
        }

        static bool GetPlayerDataByClientPrefix(ulong clientId, ref PlayerData __result) {
            if (!SplitView.Present) return true;
            bool secondaryPicker = pickerSecondaryDepth > 0 && NetworkManager.Singleton != null && clientId == RealLocalClientId(NetworkManager.Singleton);
            if (clientId != SyntheticClientId && !secondaryPicker) return true;
            __result = secondaryRecord;
            return false;
        }

        static bool GetPlayerIndexPrefix(ulong clientId, ref int __result) {
            if (!SplitView.Present || clientId != SyntheticClientId) return true;
            __result = SyntheticClientId;
            return false;
        }

        // Role -> record. The native client answers for its own survivor, the synthetic seat for the
        // other one; a survivor nobody plays (or None) has no record. No gender is assumed here.
        static bool SurvivorDataPrefix(Survivor survivor, ref PlayerData? __result) {
            if (!SyntheticSeats) return true;
            var nm = NetworkManager.Singleton;
            if (nm == null || !IsPlayableSurvivor(survivor)) { __result = null; return false; }
            var native = PlayerData.GetHost();
            if (native.survivor == survivor) __result = native;
            else if (secondaryRecord.survivor == survivor) __result = secondaryRecord;
            else __result = null;
            return false;
        }

        // These private shortcuts make any bounds gate pass with one actor. During a local split
        // both actors are real, so the actual two-person check should decide.
        static bool NotSinglePlayerPrefix(ref bool __result) {
            if (!SyntheticSeats) return true;
            __result = false;
            return false;
        }

        // The survivor-select lobby refuses to ready when fewer than two NGO clients are connected.
        // Locally the second survivor is an actor, not a connection: make that one count check see 2.
        static readonly MethodInfo ToggleReadyMethod = AccessTools.DeclaredMethod(typeof(SurvivorSelectReady), "ToggleReadyServerRpc", new[] { typeof(ServerRpcParams) });

        void PatchReadyGate() {
            if (ToggleReadyMethod == null) { gateNotes.Add("ready gate: missing"); return; }
            try {
                gateHooks.Patch(ToggleReadyMethod, transpiler: new HarmonyMethod(typeof(CampaignInputBridge).GetMethod(nameof(ReadyCountTranspiler), BindingFlags.Static | BindingFlags.NonPublic)));
            } catch (Exception ex) { gateNotes.Add("ready gate: " + ex.Message); }
        }

        static int ReadyClientCount(IReadOnlyList<ulong> clients) {
            int count = clients == null ? 0 : clients.Count;
            if (count >= 2) return count;
            var nm = NetworkManager.Singleton;
            return nm != null && nm.IsHost && nm.IsListening ? 2 : count;
        }

        static IEnumerable<CodeInstruction> ReadyCountTranspiler(IEnumerable<CodeInstruction> instructions) {
            var list = new List<CodeInstruction>(instructions);
            var replacement = typeof(CampaignInputBridge).GetMethod(nameof(ReadyClientCount), BindingFlags.Static | BindingFlags.NonPublic);
            for (int i = 0; i < list.Count; i++) {
                if (!(list[i].operand is MethodInfo method) || method.Name != "get_Count" || method.IsStatic) continue;
                if (method.DeclaringType == null || !method.DeclaringType.IsGenericType) continue;
                var definition = method.DeclaringType.GetGenericTypeDefinition();
                if (definition != typeof(IReadOnlyCollection<>) && definition != typeof(IReadOnlyList<>)) continue;
                list[i] = new CodeInstruction(OpCodes.Call, replacement);
            }
            return list;
        }
    }
}
