using System;
using System.Reflection;
using HarmonyLib;
using UnityEngine;

namespace ScratchCreek.LocalCoop {
    // Stock: each machine has its own dialogue system, and "is Marcus/Tessa in a conversation" is set when that
    // machine's conversation starts and cleared when it ends - both by the local survivor. Locally one dialogue
    // system serves both seats, and the start and the end of one conversation can run in different seat scopes
    // (second seat presses Talk, the end fires in the native scope) - then the starter's flag stays true forever
    // and every later "talk when players are close" waits for nothing. With one shared dialogue system nobody is
    // in a conversation while it is idle, so the flags follow it.
    public sealed partial class CampaignInputBridge {
        static readonly FieldInfo MarcusInConvoField = AccessTools.Field(typeof(GameplayManager), "isMarcusInConversation");
        static readonly FieldInfo TessaInConvoField = AccessTools.Field(typeof(GameplayManager), "isTessaInConversation");
        static PropertyInfo convoFlagValueProp;
        static float convoIdleSince = -1f;

        void BindConvoFlags(Harmony hooks, BindingFlags flags) {
            var tick = AccessTools.DeclaredMethod(typeof(GameplayManager), "PerTickPlayersProximityCheck");
            if (tick != null && MarcusInConvoField != null && TessaInConvoField != null)
                hooks.Patch(tick, prefix: new HarmonyMethod(typeof(CampaignInputBridge).GetMethod(nameof(ProximityCheckFlagsPrefix), flags)));
            else gateNotes.Add("seat story: conversation flags / PerTickPlayersProximityCheck missing");
        }

        static bool ReadFlag(FieldInfo f, GameplayManager gm) {
            var nv = f.GetValue(gm);
            if (nv == null) return false;
            if (convoFlagValueProp == null) convoFlagValueProp = nv.GetType().GetProperty("Value");
            return convoFlagValueProp != null && (bool)convoFlagValueProp.GetValue(nv, null);
        }

        static void ClearFlag(FieldInfo f, GameplayManager gm) {
            var nv = f.GetValue(gm);
            if (nv != null && convoFlagValueProp != null) convoFlagValueProp.SetValue(nv, false, null);
        }

        static void ProximityCheckFlagsPrefix(GameplayManager __instance) {
            if (!SplitView.Present || __instance == null || !__instance.IsServer) { convoIdleSince = -1f; return; }
            if (ConversationActive() || pendingConvos.Count > 0) { convoIdleSince = -1f; return; }
            if (convoIdleSince < 0f) { convoIdleSince = Time.time; return; }
            if (Time.time - convoIdleSince < 0.5f) return;
            try {
                bool m = ReadFlag(MarcusInConvoField, __instance), t = ReadFlag(TessaInConvoField, __instance);
                if (!m && !t) return;
                if (m) ClearFlag(MarcusInConvoField, __instance);
                if (t) ClearFlag(TessaInConvoField, __instance);
                self?.Logger.LogInfo("Conversation flags cleared while the shared dialogue system is idle (Marcus=" + m + ", Tessa=" + t + ").");
            } catch (Exception ex) { self?.WarnOnce("Conversation flag sync failed: " + ex.Message); }
        }
    }
}
