using System;
using System.Collections;
using System.Collections.Generic;
using System.Reflection;
using HarmonyLib;
using UnityEngine;

namespace ScratchCreek.LocalCoop {
    // (e) Audit of "only on the local player's machine" sounds (IsLocalPlayerMarcus/IsOwner next to a Play call).
    // On two PCs each player hears their own copy; in split only the native seat's branch runs, so a sound meant
    // for the second seat's character was silent. Only sounds are added here (no story logic is re-run):
    //  - chase alerts (ComeOutAndChasePlayers*): each PC gasps its own character -> both gasps;
    //  - the chapter-6 hunter that only hunts Tessa: surprise sting, far-hunt music and relief riser on Tessa's PC;
    //  - the guest running to Tessa: running breathing on Tessa's PC;
    //  - the water cooler with playSoundLocally: heard by the drinker, who may be the second seat.
    // Duplicates (when a dual-run already played the same key) are removed by the dedup in CampaignSplitAudioMix.
    public sealed partial class CampaignInputBridge {
        static readonly FieldInfo JdSurprise = AccessTools.Field(typeof(JuliaDarkNPC), "surpriseAS");
        static readonly FieldInfo JdFarHunt = AccessTools.Field(typeof(JuliaDarkNPC), "farHuntAS");
        static readonly FieldInfo JdCupAmb = AccessTools.Field(typeof(JuliaDarkNPC), "cupOfWaterAmbAS");
        static readonly FieldInfo JdFarHuntVol = AccessTools.Field(typeof(JuliaDarkNPC), "iFarHuntVolume");
        static readonly FieldInfo JdCupAmbVol = AccessTools.Field(typeof(JuliaDarkNPC), "iCupOfWaterAmbVolume");
        static readonly FieldInfo ConnorSurprise = AccessTools.Field(typeof(ConnorNPC), "surpriseAS");
        static readonly FieldInfo NpcHuntStarted = AccessTools.Field(typeof(NPCBase), "huntStarted");
        static readonly FieldInfo GuestBreath = AccessTools.Field(typeof(GuestNPC), "runningBreathing");
        static readonly FieldInfo GuestRunning = AccessTools.Field(typeof(GuestNPC), "runningToTessa");
        static readonly FieldInfo CoolerAS = AccessTools.Field(typeof(WaterCooler), "AS");
        static readonly FieldInfo CoolerLocal = AccessTools.Field(typeof(WaterCooler), "playSoundLocally");
        static readonly Dictionary<int, float> seatSoundOnce = new Dictionary<int, float>();

        void BindSplitAudioSeats(Harmony hooks, BindingFlags flags) {
            var t = typeof(CampaignInputBridge);
            void Post(Type type, string name, string fix) {
                var m = AccessTools.DeclaredMethod(type, name);
                if (m == null) { gateNotes.Add("seat audio: " + type.Name + "." + name + " missing"); return; }
                hooks.Patch(m, postfix: new HarmonyMethod(t.GetMethod(fix, flags)));
            }
            Post(typeof(JuliaDarkNPC), "StartJuliaHuntRpc", nameof(JuliaHuntSoundPostfix));
            Post(typeof(JuliaDarkNPC), "PlayReliefSoundRpc", nameof(JuliaReliefSoundPostfix));
            Post(typeof(GuestNPC), "RunToTessaRpc", nameof(GuestBreathPostfix));
            Post(typeof(WaterCooler), "PlaySoundRpc", nameof(CoolerSoundPostfix));
            Post(typeof(ConnorNPC), "StartJuliaHuntRpc", nameof(ConnorJuliaHuntSoundPostfix));
            Post(typeof(JuliaDarkNPC), "ResetAfterDeathRpc", nameof(JuliaResetSoundPostfix));
            var key = AccessTools.DeclaredMethod(typeof(AudioManager), "PlayAudioWithKey", new[] { typeof(string), typeof(float), typeof(bool), typeof(float), typeof(bool) });
            if (key != null) hooks.Patch(key, postfix: new HarmonyMethod(t.GetMethod(nameof(PartnerGaspPostfix), flags)));
        }

        // Native seat is Marcus (the usual split) and the second seat plays Tessa.
        static bool NativeIsMarcusInSplit() {
            if (!SplitView.Present || InSecondaryScope) return false;
            var gm = GameplayManager.Instance;
            return gm != null && gm.IsLocalPlayerMarcus();
        }

        static bool OncePer(UnityEngine.Object o, int salt, float seconds) {
            int id = o.GetInstanceID() * 7 + salt;
            float now = Time.realtimeSinceStartup;
            if (seatSoundOnce.TryGetValue(id, out var at) && now - at < seconds) return false;
            seatSoundOnce[id] = now;
            return true;
        }

        static void JuliaHuntSoundPostfix(JuliaDarkNPC __instance) {
            try {
                if (!NativeIsMarcusInSplit() || __instance == null || NpcHuntStarted == null || !(bool)NpcHuntStarted.GetValue(__instance)) return;
                if (!OncePer(__instance, 1, 5f)) return;
                AudioManager.Instance?.CutOutAmbience();
                (JdCupAmb?.GetValue(__instance) as AudioSource)?.Stop();
                var s = JdSurprise?.GetValue(__instance) as AudioSource;
                if (s != null && !s.isPlaying) s.Play();
                if (self != null) self.StartCoroutine(JuliaFarHuntLater(__instance));
                self?.Logger.LogInfo("Seat sound added: hunt sting for the second seat (JuliaDarkNPC).");
            } catch (Exception ex) { self?.WarnOnce("Seat sound (hunt) failed: " + ex.Message); }
        }

        static IEnumerator JuliaFarHuntLater(JuliaDarkNPC npc) {
            yield return new WaitForSeconds(1f);
            if (npc == null || !SplitView.Present) yield break;
            var f = JdFarHunt?.GetValue(npc) as AudioSource;
            if (f != null && !f.isPlaying) f.Play();
        }

        static void JuliaReliefSoundPostfix(JuliaDarkNPC __instance) {
            if (!NativeIsMarcusInSplit() || __instance == null || !OncePer(__instance, 2, 5f)) return;
            // Only the Execute pass of the RPC should add it; the send pass returns before the body. Both passes run this
            // postfix, OncePer keeps one.
            try { AudioManager.Instance?.PlayAudioWithKey("riser"); self?.Logger.LogInfo("Seat sound added: relief riser for the second seat."); }
            catch (Exception ex) { self?.WarnOnce("Seat sound (riser) failed: " + ex.Message); }
        }

        static void GuestBreathPostfix(GuestNPC __instance) {
            if (!NativeIsMarcusInSplit() || __instance == null || GuestRunning == null || !(bool)GuestRunning.GetValue(__instance)) return;
            var s = GuestBreath?.GetValue(__instance) as AudioSource;
            if (s != null && !s.isPlaying && OncePer(__instance, 3, 3f)) { s.Play(); self?.Logger.LogInfo("Seat sound added: running breathing for the second seat."); }
        }

        static void CoolerSoundPostfix(WaterCooler __instance, bool isLocalPlayerMarcus) {
            if (!SplitView.Present || __instance == null || CoolerLocal == null || !(bool)CoolerLocal.GetValue(__instance)) return;
            var gm = GameplayManager.Instance;
            if (gm == null || isLocalPlayerMarcus == gm.IsLocalPlayerMarcus()) return; // stock already played it
            var s = CoolerAS?.GetValue(__instance) as AudioSource;
            if (s != null && !s.isPlaying && OncePer(__instance, 4, 0.5f)) { s.Play(); self?.Logger.LogInfo("Seat sound added: water cooler for the drinker on the second seat."); }
        }

        // Second-seat sting when the hunt in the guided-tour scene starts (stock: Tessa's PC only).
        static void ConnorJuliaHuntSoundPostfix(ConnorNPC __instance) {
            try {
                if (!NativeIsMarcusInSplit() || __instance == null || !OncePer(__instance, 5, 5f)) return;
                AudioManager.Instance?.CutOutAmbience();
                var s = ConnorSurprise?.GetValue(__instance) as AudioSource;
                if (s != null && !s.isPlaying) s.Play();
                self?.Logger.LogInfo("Seat sound added: hunt sting for the second seat (ConnorNPC).");
            } catch (Exception ex) { self?.WarnOnce("Seat sound (Connor sting) failed: " + ex.Message); }
        }

        // After a reset the second seat's hunt music must stop and its room tone come back (stock: Tessa's PC only).
        static void JuliaResetSoundPostfix(JuliaDarkNPC __instance) {
            try {
                if (!NativeIsMarcusInSplit() || __instance == null || !OncePer(__instance, 6, 2f)) return;
                var far = JdFarHunt?.GetValue(__instance) as AudioSource;
                if (far != null) { far.Stop(); if (JdFarHuntVol != null) far.volume = (float)JdFarHuntVol.GetValue(__instance); }
                var cup = JdCupAmb?.GetValue(__instance) as AudioSource;
                if (cup != null) {
                    DG.Tweening.DOTween.Kill(cup, false);
                    cup.Stop();
                    if (JdCupAmbVol != null) cup.volume = (float)JdCupAmbVol.GetValue(__instance);
                    cup.Play();
                }
                self?.Logger.LogInfo("Seat sound reset for the second seat (JuliaDarkNPC).");
            } catch (Exception ex) { self?.WarnOnce("Seat sound (reset) failed: " + ex.Message); }
        }

        static void PartnerGaspPostfix(AudioManager __instance, string key, float volume) {
            if (partnerSoundBusy || !SplitView.Present || __instance == null || key == null) return;
            string partner = key == "MaleGasp" ? "FemaleGasp" : key == "FemaleGasp" ? "MaleGasp" : null;
            if (partner == null || !FromChaseAlert()) return;
            partnerSoundBusy = true;
            try { __instance.PlayAudioWithKey(partner, volume); self?.Logger.LogInfo("Partner sound added: " + partner + " (chase alert)."); }
            catch (Exception ex) { self?.WarnOnce("Partner gasp failed: " + ex.Message); }
            finally { partnerSoundBusy = false; }
        }

        static bool FromChaseAlert() {
            try {
                var st = new System.Diagnostics.StackTrace(2, false);
                for (int i = 0; i < st.FrameCount && i < 14; i++) {
                    var m = st.GetFrame(i)?.GetMethod();
                    if (m == null) continue;
                    var n = (m.DeclaringType == null ? "" : m.DeclaringType.Name) + "." + m.Name;
                    // ComeOutAndChasePlayer(s)Rpc: every PC gasps its own character -> both gasps in split.
                    // StartChaseAfterDelay (cultists) gasps only the spotted survivor; stock already plays that one copy.
                    if (n.Contains("ComeOutAndChasePlayer")) return true;
                }
            } catch { }
            return false;
        }
    }
}
