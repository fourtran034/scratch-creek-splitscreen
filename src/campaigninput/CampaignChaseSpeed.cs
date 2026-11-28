using System.Reflection;
using HarmonyLib;
using UnityEngine;

namespace ScratchCreek.LocalCoop {
    // Chases cap running speed (EnableSpeedOverride: sprint 4 m/s instead of 6) on "the local" controller only, so
    // in split the second player outran the stock chase. Mirror the override on/off to the partner actor.
    public sealed partial class CampaignInputBridge {
        static bool mirroringSpeed;

        void BindChaseSpeed(Harmony hooks, BindingFlags flags) {
            var on = AccessTools.DeclaredMethod(typeof(FirstPersonController), "EnableSpeedOverride", new[] { typeof(float), typeof(float), typeof(float), typeof(float) });
            var off = AccessTools.DeclaredMethod(typeof(FirstPersonController), "DisableSpeedOverride", System.Type.EmptyTypes);
            if (on == null || off == null) { gateNotes.Add("chase speed: EnableSpeedOverride/DisableSpeedOverride missing"); return; }
            hooks.Patch(on, postfix: new HarmonyMethod(typeof(CampaignInputBridge).GetMethod(nameof(SpeedOverrideOnPostfix), flags)));
            hooks.Patch(off, postfix: new HarmonyMethod(typeof(CampaignInputBridge).GetMethod(nameof(SpeedOverrideOffPostfix), flags)));
        }

        static FirstPersonController SpeedPartner(FirstPersonController fpc) {
            if (mirroringSpeed || fpc == null || !SplitView.Active) return null;
            var gm = GameplayManager.Instance;
            if (gm == null || gm.marcusTransfrom == null || gm.tessaTransfrom == null) return null;
            var m = gm.marcusTransfrom.GetComponent<FirstPersonController>();
            var t = gm.tessaTransfrom.GetComponent<FirstPersonController>();
            if (ReferenceEquals(fpc, m)) return t;
            if (ReferenceEquals(fpc, t)) return m;
            return null;
        }

        static void SpeedOverrideOnPostfix(FirstPersonController __instance, float walkSpeedOverride, float sprintSpeedOverride, float sprintBobAmountOverride, float sprintFovOverride) {
            var other = SpeedPartner(__instance);
            if (other == null) return;
            mirroringSpeed = true;
            try { other.EnableSpeedOverride(walkSpeedOverride, sprintSpeedOverride, sprintBobAmountOverride, sprintFovOverride); }
            finally { mirroringSpeed = false; }
            self?.Logger.LogInfo("Chase speed override mirrored to " + other.name + " (sprint " + sprintSpeedOverride + ").");
        }

        static void SpeedOverrideOffPostfix(FirstPersonController __instance) {
            var other = SpeedPartner(__instance);
            if (other == null) return;
            mirroringSpeed = true;
            try { other.DisableSpeedOverride(); } finally { mirroringSpeed = false; }
        }
    }
}
