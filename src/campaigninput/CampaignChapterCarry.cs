using System;
using System.Reflection;
using FTF.Save;
using HarmonyLib;
using UnityEngine;

namespace ScratchCreek.LocalCoop {
    // ScratchCreekEndTrigger.LoadParsonage stores what the LOCAL survivor carries (flashlight on/off, suitcase) under
    // Male*/Female* keys; Parsonage's SetupPlayers reads them back per survivor (the secondary setup pass reads the
    // second seat's keys). Stock only writes the native seat's keys, so the second seat would arrive empty-handed or
    // with a stale value from an older run. Write the second seat's keys too, from that seat's own hands, before the
    // stock code saves the file.
    public sealed partial class CampaignInputBridge {
        void BindChapterCarry(Harmony hooks, BindingFlags flags) {
            var end = AccessTools.DeclaredMethod(typeof(ScratchCreekEndTrigger), "LoadParsonage", Type.EmptyTypes);
            if (end == null) { gateNotes.Add("chapter carry: ScratchCreekEndTrigger.LoadParsonage missing"); return; }
            hooks.Patch(end, prefix: new HarmonyMethod(typeof(CampaignInputBridge).GetMethod(nameof(LoadParsonagePrefix), flags)));
        }

        static readonly FieldInfo LoadingParsonageField = AccessTools.DeclaredField(typeof(ScratchCreekEndTrigger), "isLoadingParsonage");

        // Whichever seat's scope runs the stock save (the trigger context can be either seat: the end trigger fires for
        // the player who walks in last), the OTHER seat's keys are written here from that seat's own hands.
        static void LoadParsonagePrefix(ScratchCreekEndTrigger __instance) {
            try {
                if (!SplitView.Present) return;
                if (LoadingParsonageField != null && (bool)LoadingParsonageField.GetValue(__instance)) return;
                var gm = GameplayManager.Instance;
                if (gm == null || !IsPlayableSurvivor(secondaryRecord.survivor)) return;
                var otherSurvivor = InSecondaryScope ? OppositeSurvivor(secondaryRecord.survivor) : secondaryRecord.survivor;
                var actor = InSecondaryScope ? ActorOf(gm, otherSurvivor) : SecondaryActor(gm);
                var handler = actor == null ? null : actor.GetComponent<InteractionHandler>();
                if (handler == null) return;
                string who = otherSurvivor == Survivor.Marcus ? "Male" : "Female";
                bool flashlight = false, lightOn = false, suitcase = false;
                if (handler.IsHolding()) {
                    if (handler.currentItem is Flashlight f) { flashlight = true; lightOn = f.IsOn(); }
                    else if (handler.currentItem is Suitcase) suitcase = true;
                }
                EasierSave.Save(who + "HasFlashlight", flashlight);
                EasierSave.Save(who + "FlashlightOn", lightOn);
                EasierSave.Save(who + "HasSuitcase", suitcase);
                self?.Logger.LogInfo("Chapter carry: " + (InSecondaryScope ? "first" : "second") + " seat (" + otherSurvivor + ") flashlight=" + flashlight + " on=" + lightOn + " suitcase=" + suitcase + ".");
            } catch (Exception ex) { self?.WarnOnce("Chapter carry: " + ex.Message); }
        }
    }
}
