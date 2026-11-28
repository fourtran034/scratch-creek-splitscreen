using System;
using System.Collections.Generic;
using System.Reflection;
using HarmonyLib;
using UnityEngine;

namespace ScratchCreek.LocalCoop {
    // Lethal NPCs (they can catch and kill a survivor) cache "the local player" once at spawn: its controller and the
    // camera effects of a death (anomaly, blur, dream distortion, VHS, grain, blood, shake). Stock has one local player
    // per machine, so a hunt of Tessa runs on Tessa's machine with Tessa's camera. Locally the cache is the native
    // seat's, so a death of the second survivor paused, blurred and shook the first seat's half, and the second seat
    // never got its own death, respawn or reset. Two parts:
    //  (1) While the second seat's code runs (identity scope), every lethal NPC's cache points at the second seat.
    //  (2) Hunt/kill bodies that branch on "is the local player the target" run once per seat, like on two machines:
    //      the native seat first (stock), then the second seat in its scope (guards reset so the body runs again).
    public sealed partial class CampaignInputBridge {
        static readonly FieldInfo[] NpcSeatFields = BuildNpcSeatFields();
        static readonly FieldInfo InteractableFpcField = AccessTools.Field(typeof(Interactable), "firstPersonController");
        static readonly FieldInfo NpcLethalField = AccessTools.Field(typeof(NPCBase), "canNPCLethalJumpscare");
        static readonly List<NPCBase> lethalNpcs = new List<NPCBase>();
        static Camera npcSeatCam;
        static FirstPersonController npcSeatFpc;
        static object[] npcSeatValues;
        static bool npcDualRunning, npcSeatLogged;
        static readonly Dictionary<MethodBase, string[]> npcDualGuards = new Dictionary<MethodBase, string[]>();

        struct NpcSwap { internal object[] Saved; internal NPCBase[] Npcs; }

        static FieldInfo[] BuildNpcSeatFields() {
            var names = new[] { "anomaly", "blurFocus", "distortionDream", "realVHS", "filmGrain", "bloodPlus", "cameraShake" };
            var list = new List<FieldInfo>();
            foreach (var n in names) { var f = AccessTools.Field(typeof(NPCBase), n); if (f != null) list.Add(f); }
            return list.ToArray();
        }

        void BindNpcSeat(Harmony hooks, BindingFlags flags) {
            var spawned = AccessTools.DeclaredMethod(typeof(NPCBase), "InteractionHandler_OnPlayerSpawned");
            if (spawned != null) hooks.Patch(spawned, postfix: new HarmonyMethod(typeof(CampaignInputBridge).GetMethod(nameof(NpcSpawnedPostfix), flags)));
            else gateNotes.Add("npc seat: NPCBase.InteractionHandler_OnPlayerSpawned missing");
            if (NpcSeatFields.Length != 7 || InteractableFpcField == null) gateNotes.Add("npc seat: cached fields missing (" + NpcSeatFields.Length + ")");

            var henry = typeof(HenryDarkNPC);
            NpcDualRun(hooks, flags, henry, "StartHuntImmediate", "huntStarted");
            NpcDualRun(hooks, flags, henry, "LungeAtPlayerRpc");
            NpcDualRun(hooks, flags, typeof(ConnorNPC), "StartConnorHuntRpc", "huntStarted");
            NpcDualRun(hooks, flags, typeof(ConnorNPC), "LungeAtPlayerRpc");
            NpcDualRun(hooks, flags, typeof(BobbyDarkNPC), "StartBobbyHuntRpc", "huntStarted");
            NpcDualRun(hooks, flags, typeof(BobbyDarkNPC), "LungeAtPlayerRpc");
            NpcDualRun(hooks, flags, typeof(CultistNPC), "LungeAtPlayerRpc");
            // Chapter 7: the two hunters there kill the same way; a death always respawns both survivors.
            NpcDualRun(hooks, flags, typeof(EndBillNPC), "StartBillHuntRpc", "huntStarted");
            NpcDualRun(hooks, flags, typeof(EndBillNPC), "LungeAtPlayerRpc");
            NpcDualRun(hooks, flags, typeof(EndBuckNPC), "StartBuckHuntRpc", "huntStarted");
            NpcDualRun(hooks, flags, typeof(EndBuckNPC), "LungeAtPlayerRpc");
            AsSurvivor(hooks, flags, typeof(EndBillNPC), "RespawnTessaRpc", Survivor.Tessa);
            // Tessa's respawns are RPCs whose body is only hers.
            AsSurvivor(hooks, flags, henry, "RespawnTessaOutsideRoomRpc", Survivor.Tessa);
            AsSurvivor(hooks, flags, henry, "CheckRespawnRequiredForTessaForPatrolDeathRpc", Survivor.Tessa);
        }

        void NpcDualRun(Harmony hooks, BindingFlags flags, Type type, string method, params string[] guards) {
            var m = AccessTools.DeclaredMethod(type, method);
            if (m == null) { gateNotes.Add("npc seat: " + type.Name + "." + method + " missing"); return; }
            npcDualGuards[m] = guards;
            hooks.Patch(m, prefix: new HarmonyMethod(typeof(CampaignInputBridge).GetMethod(nameof(NpcDualRunPrefix), flags)),
                postfix: new HarmonyMethod(typeof(CampaignInputBridge).GetMethod(nameof(NpcDualRunPostfix), flags)));
        }

        static readonly FieldInfo RpcStageField = AccessTools.Field(typeof(Unity.Netcode.NetworkBehaviour), "__rpc_exec_stage");
        static object rpcExecuteValue;

        static bool IsRpcMethod(MethodBase m) => m.Name.EndsWith("Rpc", StringComparison.Ordinal);

        // An RPC body runs when the stage is Execute (the call that only sends must not run the second seat's copy).
        static void NpcDualRunPrefix(object __instance, MethodBase __originalMethod, out bool __state) {
            __state = true;
            if (!IsRpcMethod(__originalMethod) || RpcStageField == null) return;
            try { __state = RpcStageField.GetValue(__instance).ToString() == "Execute"; } catch { __state = true; }
        }

        static void NpcDualRunPostfix(object __instance, MethodBase __originalMethod, object[] __args, bool __state) {
            if (!__state) return;
            if (npcDualRunning || asSurvivorRunning || InSecondaryScope || !SplitView.Present || !IsPlayableSurvivor(secondaryRecord.survivor)) return;
            if (!npcDualGuards.TryGetValue(__originalMethod, out var guards)) return;
            npcDualRunning = true;
            EnterSecondaryScope();
            try {
                foreach (var g in guards) { var f = AccessTools.Field(__originalMethod.DeclaringType, g); if (f != null && f.FieldType == typeof(bool)) f.SetValue(__instance, false); }
                self?.Logger.LogInfo("Second seat also runs " + __originalMethod.DeclaringType.Name + "." + __originalMethod.Name + " (" + string.Join(",", Array.ConvertAll(__args ?? new object[0], a => a == null ? "null" : a.ToString())) + ") as " + secondaryRecord.survivor + ".");
                if (IsRpcMethod(__originalMethod) && RpcStageField != null) {
                    // Run the body directly (as the RPC handler does), never as a new send.
                    if (rpcExecuteValue == null) rpcExecuteValue = Enum.Parse(RpcStageField.FieldType, "Execute");
                    RpcStageField.SetValue(__instance, rpcExecuteValue);
                }
                __originalMethod.Invoke(__instance, __args);
            } catch (TargetInvocationException ex) { self?.WarnOnce("Second-seat NPC run failed: " + (ex.InnerException ?? ex).Message); }
            catch (Exception ex) { self?.WarnOnce("Second-seat NPC run failed: " + ex.Message); }
            finally { ExitSecondaryScope(); npcDualRunning = false; }
        }

        static void NpcSpawnedPostfix(NPCBase __instance) {
            try {
                if (__instance == null || NpcLethalField == null || !(bool)NpcLethalField.GetValue(__instance)) return;
                lethalNpcs.RemoveAll(n => n == null);
                if (!lethalNpcs.Contains(__instance)) lethalNpcs.Add(__instance);
            } catch { }
        }

        // Called from OpenSecondaryFrame with the second seat's controller (statics already point at it).
        static NpcSwap EnterNpcSeat(FirstPersonController fpc) {
            var swap = default(NpcSwap);
            if (fpc == null || lethalNpcs.Count == 0 || InteractableFpcField == null) return swap;
            try {
                var cam = fpc.playerCamera;
                if (cam == null) return swap;
                if (!ReferenceEquals(cam, npcSeatCam) || !ReferenceEquals(fpc, npcSeatFpc) || npcSeatValues == null) {
                    npcSeatCam = cam; npcSeatFpc = fpc;
                    npcSeatValues = new object[NpcSeatFields.Length];
                    for (int i = 0; i < NpcSeatFields.Length; i++) npcSeatValues[i] = cam.gameObject.GetComponent(NpcSeatFields[i].FieldType);
                    if (!npcSeatLogged) {
                        npcSeatLogged = true;
                        int found = 0; foreach (var v in npcSeatValues) if (v as UnityEngine.Object != null) found++;
                        self?.Logger.LogInfo("Lethal NPCs follow the second seat in its scope: " + lethalNpcs.Count + " NPCs, " + found + "/" + NpcSeatFields.Length + " camera effects on its camera.");
                    }
                }
                int n = lethalNpcs.Count, k = NpcSeatFields.Length + 1;
                swap.Npcs = lethalNpcs.ToArray();
                swap.Saved = new object[n * k];
                for (int j = 0; j < n; j++) {
                    var npc = swap.Npcs[j];
                    if (npc == null) continue;
                    swap.Saved[j * k] = InteractableFpcField.GetValue(npc);
                    InteractableFpcField.SetValue(npc, fpc);
                    for (int i = 0; i < NpcSeatFields.Length; i++) {
                        swap.Saved[j * k + 1 + i] = NpcSeatFields[i].GetValue(npc);
                        var v = npcSeatValues[i];
                        if (v as UnityEngine.Object != null) NpcSeatFields[i].SetValue(npc, v);
                    }
                }
            } catch (Exception ex) { self?.WarnOnce("Lethal NPC seat swap failed: " + ex.Message); }
            return swap;
        }

        static void ExitNpcSeat(NpcSwap swap) {
            if (swap.Npcs == null || swap.Saved == null) return;
            try {
                int k = NpcSeatFields.Length + 1;
                for (int j = 0; j < swap.Npcs.Length; j++) {
                    var npc = swap.Npcs[j];
                    if (npc == null) continue;
                    InteractableFpcField.SetValue(npc, swap.Saved[j * k]);
                    for (int i = 0; i < NpcSeatFields.Length; i++) NpcSeatFields[i].SetValue(npc, swap.Saved[j * k + 1 + i]);
                }
            } catch (Exception ex) { self?.WarnOnce("Lethal NPC seat restore failed: " + ex.Message); }
        }
    }
}
