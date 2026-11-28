using System;
using System.Collections.Generic;
using System.Reflection;
using BepInEx.Configuration;
using HarmonyLib;
using UnityEngine;

namespace ScratchCreek.LocalCoop {
    // The game decides "the player" by comparing the entering collider with
    // InteractionHandler.Instance.firstPersonController. With one client that singleton is a single
    // actor, so every trigger ignored the second seat: doors, flashlights, scripted zones.
    // While any local actor is inside a trigger callback, Instance is pointed at that actor and
    // restored right after, so each player triggers the world exactly like the original game.
    public sealed partial class CampaignInputBridge {
        // The seat that is running a trigger callback is carried in per-call state: Instance (what the stock
        // "is this the local player" comparisons read) and the survivor identity (what IsLocalPlayerMarcus() reads).
        // Both are restored in the finalizer, so nested callbacks and exceptions cannot leak either one.
        struct TriggerScope { internal InstanceScope Instance; internal LocalSwap Local; internal GmLocal Gm; internal bool IdentitySet; internal int SavedDepth; }
        static GameplayManager triggerGm;
        static FirstPersonController triggerMarcus, triggerTessa;
        ConfigEntry<bool> triggerContext;
        static bool triggerContextOn;

        void BindTriggerContext(Harmony hooks, BindingFlags flags) {
            try {
                InstallTriggerContext(hooks, flags);
            } catch (Exception ex) {
                triggerContextOn = false;
                Logger.LogWarning("Trigger context failed: " + ex);
            }
        }

        void InstallTriggerContext(Harmony hooks, BindingFlags flags) {
            triggerContext = Config.Bind("CampaignInput", "TriggerContext", true, "Point InteractionHandler.Instance at whichever seat enters a trigger, so both players trigger the world.");
            triggerContextOn = triggerContext.Value;
            if (!triggerContextOn || HandlerInstanceField == null) { Logger.LogWarning("Trigger context disabled."); return; }
            var methodFlags = flags | BindingFlags.Static;
            var prefix = new HarmonyMethod(typeof(CampaignInputBridge).GetMethod(nameof(TriggerPrefix), methodFlags));
            var finalizer = new HarmonyMethod(typeof(CampaignInputBridge).GetMethod(nameof(TriggerFinalizer), methodFlags));
            int patched = 0, failed = 0;
            var names = new[] { "OnTriggerEnter", "OnTriggerStay", "OnTriggerExit" };
            foreach (var type in typeof(GameplayManager).Assembly.GetTypes()) {
                if (type == null || !typeof(MonoBehaviour).IsAssignableFrom(type)) continue;
                foreach (var name in names) {
                    MethodInfo method = null;
                    try { method = type.GetMethod(name, flags, null, new[] { typeof(Collider) }, null); } catch { continue; }
                    if (method == null || method.IsAbstract || method.DeclaringType == typeof(MonoBehaviour)) continue;
                    try { hooks.Patch(method, prefix: prefix, finalizer: finalizer); patched++; } catch { failed++; }
                }
            }
            Logger.LogInfo("Trigger context ready: " + patched + " trigger callbacks, " + failed + " skipped.");
        }

        static bool ResolveTriggerActors(GameplayManager gm) {
            if (!ReferenceEquals(gm, triggerGm) || triggerMarcus == null || triggerTessa == null) {
                triggerGm = gm;
                triggerMarcus = gm.marcusTransfrom == null ? null : gm.marcusTransfrom.GetComponent<FirstPersonController>();
                triggerTessa = gm.tessaTransfrom == null ? null : gm.tessaTransfrom.GetComponent<FirstPersonController>();
            }
            return triggerMarcus != null && triggerTessa != null;
        }

        static void TriggerPrefix(Collider __0, out TriggerScope __state) {
            __state = default;
            if (!triggerContextOn || __0 == null || HandlerInstanceField == null) return;
            var gm = GameplayManager.Instance;
            if (gm == null || !ResolveTriggerActors(gm)) return;
            var fpc = __0.GetComponentInParent<FirstPersonController>();
            if (fpc == null || (fpc != triggerMarcus && fpc != triggerTessa)) return;
            var handler = fpc.GetComponent<InteractionHandler>();
            if (handler == null) return;
            __state.Instance = EnterInstanceScope(handler);
            __state.Local = SwapLocalPlayer(fpc);
            __state.Gm = EnterGmLocal(gm, fpc);
            if (SplitView.Present && IsPlayableSurvivor(secondaryRecord.survivor)) {
                __state.IdentitySet = true;
                __state.SavedDepth = secondaryDepth;
                secondaryDepth = ReferenceEquals(fpc.transform, SecondaryActor(gm)) ? 1 : 0;
            }
        }

        static Exception TriggerFinalizer(TriggerScope __state, Exception __exception) {
            if (__state.IdentitySet) secondaryDepth = __state.SavedDepth;
            ExitGmLocal(__state.Gm);
            RestoreLocalPlayer(__state.Local);
            ExitInstanceScope(__state.Instance);
            return __exception;
        }
    }
}
