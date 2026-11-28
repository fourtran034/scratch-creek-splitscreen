using System.Reflection;
using HarmonyLib;

namespace ScratchCreek.LocalCoop {
    // Personal sounds the stock plays only for "the local player" on its own PC. In split both players hear one
    // speaker, so the partner's matching sound is added (once, same volume).
    //  - hiding in the coffins: each PC plays its own character's heavy breathing (CoffinManager);
    //  - hiding in the trailer: each PC plays the OTHER character's breathing from that character (both heard).
    public sealed partial class CampaignInputBridge {
        static bool partnerSoundBusy;

        void BindSplitAudio(Harmony hooks, BindingFlags flags) {
            try { BindSplitAudioMix(hooks, flags); } catch (System.Exception ex) { gateNotes.Add("split audio mix: " + ex.Message); }
            var m = AccessTools.DeclaredMethod(typeof(AudioManager), "PlayAudioWithKey", new[] { typeof(string), typeof(float), typeof(bool), typeof(float), typeof(bool) });
            if (m == null) { gateNotes.Add("split audio: AudioManager.PlayAudioWithKey missing"); return; }
            hooks.Patch(m, postfix: new HarmonyMethod(typeof(CampaignInputBridge).GetMethod(nameof(PartnerSoundPostfix), flags)));
            var other = AccessTools.DeclaredMethod(typeof(AudioManager), "PlayAudioFromOtherPlayer");
            if (other != null && FromPlayerMethod != null)
                hooks.Patch(other, postfix: new HarmonyMethod(typeof(CampaignInputBridge).GetMethod(nameof(PartnerOtherSoundPostfix), flags)));
            else gateNotes.Add("split audio: PlayAudioFromOtherPlayer/PlayAudioFromThePlayer missing");
        }

        static readonly MethodInfo FromPlayerMethod = AccessTools.DeclaredMethod(typeof(AudioManager), "PlayAudioFromThePlayer");

        static void PartnerOtherSoundPostfix(AudioManager __instance, string key, float volume) {
            if (partnerSoundBusy || !SplitView.Present || __instance == null || key == null || FromPlayerMethod == null) return;
            string partner = key == "FemaleHeavyBreath" ? "MaleHeavyBreath" : key == "MaleHeavyBreath" ? "FemaleHeavyBreath" : null;
            if (partner == null) return;
            var gm = GameplayManager.Instance;
            if (gm == null) return;
            partnerSoundBusy = true;
            try {
                var ps = FromPlayerMethod.GetParameters();
                var who = System.Enum.Parse(ps[0].ParameterType, gm.IsLocalPlayerMarcus() ? "Marcus" : "Tessa");
                var args = new object[ps.Length];
                args[0] = who; args[1] = partner;
                for (int i = 2; i < ps.Length; i++) args[i] = ps[i].HasDefaultValue ? ps[i].DefaultValue : null;
                if (ps.Length > 2) args[2] = volume;
                FromPlayerMethod.Invoke(__instance, args);
                self?.Logger.LogInfo("Partner sound added: " + partner + " from " + who + ".");
            } catch (System.Exception ex) { self?.WarnOnce("Partner sound failed: " + (ex.InnerException ?? ex).Message); }
            finally { partnerSoundBusy = false; }
        }

        static void PartnerSoundPostfix(AudioManager __instance, string key, float volume) {
            if (partnerSoundBusy || !SplitView.Present || __instance == null || key == null) return;
            string partner = key == "MaleHeavyBreath" ? "femaleHeavyBreath" : key == "femaleHeavyBreath" ? "MaleHeavyBreath" : null;
            if (partner == null) return;
            partnerSoundBusy = true;
            try { __instance.PlayAudioWithKey(partner, volume); self?.Logger.LogInfo("Partner sound added: " + partner + "."); }
            catch (System.Exception ex) { self?.WarnOnce("Partner sound failed: " + ex.Message); }
            finally { partnerSoundBusy = false; }
        }
    }
}
