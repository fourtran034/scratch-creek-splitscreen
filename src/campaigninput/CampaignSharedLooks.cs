using System;
using System.Diagnostics;
using System.Reflection;
using HarmonyLib;
using UnityEngine;

namespace ScratchCreek.LocalCoop {
    // Scripted looks ("turn the head to the NPC who speaks", "look at the falling tree") are story beats that stock
    // plays on every machine: the RPC body runs on each client and turns that machine's local player. Locally the
    // body runs once and turns only the native seat. When a native-seat look comes from an RPC body that runs for
    // everybody (ClientsAndHost / Everyone / NotServer / NotMe / ClientRpc), the second seat gets the same look in its
    // own scope. Looks raised by one player's own action (no such RPC on the stack) stay with that player.
    public sealed partial class CampaignInputBridge {
        static bool sharedLookMirroring;
        static int sharedLookCount;

        void BindSharedLooks(Harmony hooks, BindingFlags flags) {
            int n = 0;
            var post = new HarmonyMethod(typeof(CampaignInputBridge).GetMethod(nameof(SharedLookPostfix), flags));
            foreach (var m in typeof(FirstPersonController).GetMethods(BindingFlags.Instance | BindingFlags.Public | BindingFlags.DeclaredOnly)) {
                if (m.Name != "LookAtTarget" && m.Name != "LookAtTargetContinuously") continue;
                hooks.Patch(m, postfix: post); n++;
            }
            if (n == 0) gateNotes.Add("shared looks: FirstPersonController.LookAtTarget missing");
            Logger.LogInfo("Shared looks ready (" + n + " hooks): story looks from shared RPCs turn both seats.");
        }

        static void SharedLookPostfix(FirstPersonController __instance, MethodBase __originalMethod, object[] __args) {
            if (sharedLookMirroring || InSecondaryScope || !SplitView.Active || SplitView.Suspended) return;
            var me = self;
            try {
                var native = FindNativePlayer(Unity.Netcode.NetworkManager.Singleton);
                if (native == null || !ReferenceEquals(native, __instance)) return;
                var actor = SecondaryActor(GameplayManager.Instance);
                var second = actor == null ? null : actor.GetComponent<FirstPersonController>();
                if (second == null || ReferenceEquals(second, __instance)) return;
                string rpc = SharedRpcOnStack(out var rerun, out var rerunOwner);
                if (rpc == null) return;
                sharedLookMirroring = true;
                EnterSecondaryScope();
                try {
                    // A shared beat that aims per seat (passenger vs driver) runs again in the second seat's scope.
                    if (rerun != null) rerun.Invoke(rerunOwner, null);
                    else __originalMethod.Invoke(second, __args);
                }
                finally { ExitSecondaryScope(); sharedLookMirroring = false; }
                if (sharedLookCount++ < 12 && me != null) me.Logger.LogInfo("Shared look mirrored to the second seat (" + __originalMethod.Name + " from " + rpc + ").");
            } catch (Exception ex) { me?.WarnOnce("Shared look mirror failed: " + ex.Message); sharedLookMirroring = false; }
        }

        static System.Collections.Generic.HashSet<Type> dualRunTypes;
        static System.Collections.Generic.HashSet<Type> DualRunTypes() {
            if (dualRunTypes != null && dualRunTypes.Count > 0) return dualRunTypes;
            dualRunTypes = new System.Collections.Generic.HashSet<Type>();
            foreach (var k in npcDualGuards.Keys) if (k?.DeclaringType != null) dualRunTypes.Add(k.DeclaringType);
            return dualRunTypes;
        }

        // Name of the RPC whose body is running for every client, or null.
        // World beats that stock plays on every machine from a timeline/coroutine (no RPC on the stack): both
        // survivors ride in the same car there, so both look.
        static readonly string[] SharedLookBeats = { "TreeFallDownWait", "LookAtGasStation", "MakePlayerLookAtBuckTruck" };
        static readonly MethodInfo BuckTruckLook = AccessTools.DeclaredMethod(typeof(GameplayManagerRoseburg), "MakePlayerLookAtBuckTruck");

        static readonly System.Collections.Generic.Dictionary<MethodBase, int> rpcKindCache = new System.Collections.Generic.Dictionary<MethodBase, int>();
        static readonly Assembly GameAssembly = typeof(GameplayManager).Assembly;

        static MethodBase FrameMethod(StackFrame f) {
            MethodBase m = null;
            try { m = Harmony.GetMethodFromStackframe(f); } catch { }
            if (m == null) m = f.GetMethod();
            return m;
        }

        // 0 = not an RPC, 1 = RPC for every client, 2 = RPC for one machine. Attributes are read only from plain
        // game methods (never from Harmony's dynamic wrappers - reading those crashes Mono natively), once each.
        static int RpcKind(MethodBase m) {
            if (m == null || m is System.Reflection.Emit.DynamicMethod || m.DeclaringType == null || m.Module == null || m.Module.Assembly != GameAssembly) return 0;
            if (!m.Name.EndsWith("Rpc", StringComparison.Ordinal)) return 0;
            if (rpcKindCache.TryGetValue(m, out var k)) return k;
            k = 0;
            try {
                foreach (var a in m.GetCustomAttributesData()) {
                    var an = a.AttributeType.Name;
                    if (an == "ClientRpcAttribute") { k = 1; break; }
                    if (an != "RpcAttribute") continue;
                    k = 2;
                    if (a.ConstructorArguments.Count > 0) {
                        var arg = a.ConstructorArguments[0];
                        string target = arg.ArgumentType.IsEnum ? Enum.GetName(arg.ArgumentType, arg.Value) : Convert.ToString(arg.Value);
                        if (target == "ClientsAndHost" || target == "Everyone" || target == "NotServer" || target == "NotMe") k = 1;
                    }
                    break;
                }
            } catch { k = 0; }
            rpcKindCache[m] = k;
            return k;
        }

        static string SharedRpcOnStack(out MethodInfo rerun, out object rerunOwner) {
            rerun = null; rerunOwner = null;
            var frames = new StackTrace(2, false).GetFrames();
            if (frames == null) return null;
            var methods = new MethodBase[Mathf.Min(frames.Length, 40)];
            for (int i = 0; i < methods.Length; i++) {
                var m = FrameMethod(frames[i]);
                methods[i] = m;
                if (m == null || m.DeclaringType == null) continue;
                // Hunter bodies branch on "is the local player the target" and already run once per seat (NpcDualRun):
                // their looks belong to the hunted seat only.
                if (DualRunTypes().Contains(m.DeclaringType)) return null;
                string full = m.DeclaringType.FullName ?? "";
                if (full.IndexOf("Interactable", StringComparison.Ordinal) >= 0 || full.IndexOf("InteractionHandler", StringComparison.Ordinal) >= 0
                    || full.IndexOf("OptionsCanvasManager", StringComparison.Ordinal) >= 0) return null;
            }
            for (int i = 0; i < methods.Length && i < 4; i++) {
                var m = methods[i];
                if (m == null || m.DeclaringType == null) continue;
                string full = m.DeclaringType.FullName + "." + m.Name;
                if (full.IndexOf("GameplayManagerRoseburg", StringComparison.Ordinal) < 0) continue;
                foreach (var beat in SharedLookBeats) {
                    if (full.IndexOf(beat, StringComparison.Ordinal) < 0) continue;
                    if (beat == "MakePlayerLookAtBuckTruck") { rerun = BuckTruckLook; rerunOwner = GameplayManager.Instance; if (rerun == null || rerunOwner == null) return null; }
                    return "GameplayManagerRoseburg." + beat;
                }
            }
            foreach (var m in methods) {
                int k = RpcKind(m);
                if (k == 1) return m.DeclaringType.Name + "." + m.Name;
                if (k == 2) return null; // an RPC for one machine (server/owner/me): the look belongs to that player only
            }
            return null;
        }
    }
}
