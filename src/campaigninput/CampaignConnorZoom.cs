using System;
using System.Collections;
using System.Reflection;
using HarmonyLib;
using UnityEngine;

namespace ScratchCreek.LocalCoop {
    // Chapter 6: walking into the trigger in front of the museum zooms Tessa's camera on the man there (stock: only
    // on Tessa's PC, then it unsubscribes). In split the stock handler used the cached local controller = the FIRST
    // seat's camera, so with Tessa on the second seat the zoom went to Marcus' half. Here Tessa's own camera zooms,
    // whichever seat she is on; the one-off effects (sound, museum collider) run once, as stock.
    public sealed partial class CampaignInputBridge {
        static readonly FieldInfo ConnorAtFrontField = AccessTools.Field(typeof(GameplayManagerParsonageDark), "connorAtFront");
        static readonly FieldInfo ConnorNpcField = AccessTools.Field(typeof(GameplayManagerParsonageDark), "connorNPC");
        static readonly FieldInfo ConnorZoomTimeField = AccessTools.Field(typeof(GameplayManagerParsonageDark), "timeToZoomOnConnor");
        static readonly FieldInfo MuseumColliderForField = AccessTools.Field(typeof(GameplayManagerParsonageDark), "museumCollierFor");
        static readonly FieldInfo ConnorZoomTriggerField = AccessTools.Field(typeof(GameplayManagerParsonageDark), "zoomOnConnerTrigger");
        static readonly MethodInfo MuseumColliderWaitMethod = AccessTools.Method(typeof(GameplayManagerParsonageDark), "DisableMuseumColliderWait");
        static MethodInfo connorZoomHandler;

        void BindConnorZoom(Harmony hooks, BindingFlags flags) {
            var t = typeof(GameplayManagerParsonageDark);
            connorZoomHandler = AccessTools.DeclaredMethod(t, "ZoomOnConnerTrigger_onTriggerEnter", new[] { typeof(Collider) });
            if (connorZoomHandler == null || ConnorNpcField == null || ConnorAtFrontField == null) { gateNotes.Add("museum zoom: trigger handler missing"); return; }
            hooks.Patch(connorZoomHandler, prefix: new HarmonyMethod(typeof(CampaignInputBridge).GetMethod(nameof(ConnorZoomPrefix), flags)));
        }

        static bool ConnorZoomPrefix(GameplayManagerParsonageDark __instance, Collider collider) {
            if (!SplitView.Present || __instance == null) return true;
            try {
                if (!(ConnorAtFrontField.GetValue(__instance) is bool atFront) || !atFront) return false;
                if (collider == null || !collider.TryGetComponent<FirstPersonController>(out var fpc)) return false;
                var gm = (GameplayManager)__instance;
                if (gm.tessaTransfrom == null || fpc.transform != gm.tessaTransfrom) return false;   // stock: Marcus gets nothing
                var npc = ConnorNpcField.GetValue(__instance);
                var head = npc == null ? null : AccessTools.Method(npc.GetType(), "GetHeadTransform")?.Invoke(npc, null) as Transform;
                float time = ConnorZoomTimeField?.GetValue(__instance) is float f ? f : 1.5f;
                if (head != null) fpc.LookAtTargetContinuously(head, 2f, time, 2f, true, 40f);
                AudioManager.Instance?.PlayAudioWithKey("EvesdropTension");
                var cf = MuseumColliderForField?.GetValue(__instance);
                var set = cf == null ? null : AccessTools.Method(cf.GetType(), "SetColliderFor");
                if (set != null) set.Invoke(cf, new[] { Enum.ToObject(set.GetParameters()[0].ParameterType, 1) });
                if (MuseumColliderWaitMethod?.Invoke(__instance, null) is IEnumerator wait) __instance.StartCoroutine(wait);
                var trig = ConnorZoomTriggerField?.GetValue(__instance) as TriggerEvents;
                if (trig != null) trig.onTriggerEnter -= (Action<Collider>)Delegate.CreateDelegate(typeof(Action<Collider>), __instance, connorZoomHandler);
                self?.Logger.LogInfo("Museum zoom on Tessa's own camera (" + fpc.name + ").");
            } catch (Exception ex) { self?.WarnOnce("Museum zoom failed: " + (ex.InnerException ?? ex).Message); }
            return false;
        }
    }
}
