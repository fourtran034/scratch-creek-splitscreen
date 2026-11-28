using System;
using System.Collections.Generic;
using System.Reflection;
using HarmonyLib;
using UnityEngine;

namespace ScratchCreek.LocalCoop {
    // The stock interaction handler aims with ScreenPointToRay(screen center). In split screen each
    // camera only owns half of the screen, so that point lands on the edge of the viewport and the
    // ray misses what the player is looking at. While the handler runs, its camera is treated as
    // full screen, which makes the very same call produce the correct viewport-center ray.
    public sealed partial class CampaignInputBridge {
        static readonly MethodInfo HandleInteractableMethod = AccessTools.DeclaredMethod(typeof(InteractionHandler), "HandleInteractable", new[] { typeof(bool) });
        // Per-call state travels through Harmony's __state, so a nested HandleInteractable (or one whose
        // camera is already full screen / missing) can never pop another call's saved rect.
        sealed class AimState { internal Camera Cam; internal Rect Rect; }

        void BindAimFix(Harmony hooks, BindingFlags flags) {
            if (HandleInteractableMethod == null) { Logger.LogWarning("Aim fix: HandleInteractable not found."); return; }
            try {
                hooks.Patch(HandleInteractableMethod,
                    prefix: new HarmonyMethod(typeof(CampaignInputBridge).GetMethod(nameof(AimPrefix), flags | BindingFlags.Static)),
                    finalizer: new HarmonyMethod(typeof(CampaignInputBridge).GetMethod(nameof(AimFinalizer), flags | BindingFlags.Static)));
                Logger.LogInfo("Aim fix ready: interaction rays use the viewport centre of each seat.");
            } catch (Exception ex) { Logger.LogWarning("Aim fix failed: " + ex.Message); }
        }

        static void AimPrefix(InteractionHandler __instance, ref object __state) {
            __state = null;
            if (__instance == null) return;
            var cam = __instance.GetPlayerCamera();
            if (cam == null) return;
            var rect = cam.rect;
            if (rect.width >= 0.999f && rect.height >= 0.999f) return;
            __state = new AimState { Cam = cam, Rect = rect };
            cam.rect = new Rect(0f, 0f, 1f, 1f);
        }

        static Exception AimFinalizer(object __state, Exception __exception) {
            if (__state is AimState s && s.Cam != null) s.Cam.rect = s.Rect;
            return __exception;
        }
    }
}