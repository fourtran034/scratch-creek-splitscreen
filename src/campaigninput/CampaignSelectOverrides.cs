using System;
using System.Reflection;
using HarmonyLib;

namespace ScratchCreek.LocalCoop {
    // The second seat's selection is kept out of the stock Selected/DeSelected path (its prompt is drawn on its own
    // half). Harmony on Interactable.Selected does not reach overrides that do not call base: Door.Selected wrote the
    // knock/lock prompt into the FIRST seat's HUD (with the first seat's glyphs) and set door.selected while only the
    // second seat looked at it. Apply the same skip to those overrides.
    public sealed partial class CampaignInputBridge {
        static readonly Type[] SelectOverrideTypes = { typeof(Door) };

        void BindSelectOverrides(Harmony hooks, BindingFlags flags) {
            int n = 0;
            foreach (var t in SelectOverrideTypes) {
                var sel = AccessTools.DeclaredMethod(t, "Selected", new[] { typeof(InteractionHandler) });
                var desel = AccessTools.DeclaredMethod(t, "DeSelected", new[] { typeof(InteractionHandler) });
                if (sel != null) { hooks.Patch(sel, prefix: new HarmonyMethod(typeof(CampaignInputBridge).GetMethod(nameof(SelectedPrefix), flags))); n++; }
                if (desel != null) { hooks.Patch(desel, prefix: new HarmonyMethod(typeof(CampaignInputBridge).GetMethod(nameof(DeselectedPrefix), flags))); n++; }
            }
            Logger.LogInfo("Second-seat select overrides isolated: " + n + " methods.");
        }
    }
}
