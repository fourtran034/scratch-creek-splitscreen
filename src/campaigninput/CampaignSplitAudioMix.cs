using System;
using System.Collections.Generic;
using System.Reflection;
using BepInEx.Configuration;
using HarmonyLib;
using Unity.Netcode;
using UnityEngine;

namespace ScratchCreek.LocalCoop {
    public enum SplitAudioMode { Nearest, Primary }

    // Marks mirror audio sources so the split mix never wraps them.
    public sealed class SeatProxyMarker : MonoBehaviour { }

    // Per-GameObject stage of the "nearest listener" split mix. Unity allows one AudioListener (the first seat's
    // camera). When a 3D emitter is closer to the second seat, this filter fades out the original and
    // a mirror AudioSource plays the clip in the first seat's frame at the same relative position it has
    // to the second seat. Unity still applies its normal pan, distance curve, spread and priority.
    // The filter is disabled (no DSP at all) whenever the source is heard from the first seat.
    public sealed class SeatSpatializer : MonoBehaviour {
        internal readonly List<AudioSource> Sources = new List<AudioSource>();
        internal readonly List<AudioSource> Main = new List<AudioSource>();
        internal readonly List<AudioSource> Shot = new List<AudioSource>();
        internal readonly List<bool> MainHint = new List<bool>();
        internal readonly List<KeyValuePair<Behaviour, Behaviour>> FilterPairs = new List<KeyValuePair<Behaviour, Behaviour>>();
        internal GameObject ProxyGo;
        internal bool NeedSnap;      // first evaluation: pick the seat without a crossfade
        internal int Seat;           // 0 = first seat (real listener), 1 = second seat
        internal float W;            // crossfade 0..1 towards the second seat
        internal float ShotUntil;
        volatile float tgtL = 1f, tgtR = 1f;
        volatile float curL = 1f, curR = 1f;
        internal bool AtUnity => tgtL == 1f && tgtR == 1f && curL == 1f && curR == 1f;

        internal void SetGains(float l, float r) { tgtL = l; tgtR = r; }
        // Only while the component is disabled (audio thread not running it) or for a brand-new source.
        internal void SnapGains(float l, float r) { tgtL = l; tgtR = r; curL = l; curR = r; }

        void OnAudioFilterRead(float[] data, int channels) {
            float tl = tgtL, tr = tgtR, cl = curL, cr = curR;
            if (cl == 1f && cr == 1f && tl == 1f && tr == 1f) return;
            if (channels <= 0 || data == null || data.Length == 0) return;
            int frames = data.Length / channels;
            if (frames <= 0) return;
            if (cl == 0f && cr == 0f && tl == 0f && tr == 0f) { Array.Clear(data, 0, data.Length); return; }
            float dl = (tl - cl) / frames, dr = (tr - cr) / frames;
            float l = cl, r = cr;
            int i = 0;
            for (int f = 0; f < frames; f++) {
                l += dl; r += dr;
                if (channels == 1) { data[i++] *= (l + r) * 0.5f; continue; }
                data[i] *= l; data[i + 1] *= r;
                float mid = (l + r) * 0.5f;
                for (int c = 2; c < channels; c++) data[i + c] *= mid;
                i += channels;
            }
            curL = tl; curR = tr;
        }

        internal void AddSource(AudioSource s) {
            Sources.Add(s); MainHint.Add(false);
        }

        internal bool ShotBusy => ShotUntil > Time.unscaledTime;

        internal void EnsureProxies() {
            if (ProxyGo == null) {
                ProxyGo = new GameObject("SC_SeatProxy " + name);
                ProxyGo.AddComponent<SeatProxyMarker>();
                Main.Clear(); Shot.Clear(); FilterPairs.Clear();
            }
            bool added = false;
            while (Main.Count < Sources.Count) {
                var s = Sources[Main.Count];
                var pm = ProxyGo.AddComponent<AudioSource>();
                var ps = ProxyGo.AddComponent<AudioSource>();
                if (s != null) { CopySettings(s, pm); CopySettings(s, ps); }
                Main.Add(pm); Shot.Add(ps);
                added = true;
            }
            if (added && FilterPairs.Count == 0) {
                foreach (var b in GetComponents<Behaviour>()) {
                    if (b is AudioLowPassFilter || b is AudioHighPassFilter || b is AudioReverbFilter || b is AudioEchoFilter ||
                        b is AudioDistortionFilter || b is AudioChorusFilter) {
                        var copy = ProxyGo.AddComponent(b.GetType()) as Behaviour;
                        if (copy == null) continue;
                        CopyFilter(b, copy);
                        FilterPairs.Add(new KeyValuePair<Behaviour, Behaviour>(b, copy));
                    }
                }
            }
        }

        internal static void CopySettings(AudioSource s, AudioSource p) {
            p.playOnAwake = false;
            p.outputAudioMixerGroup = s.outputAudioMixerGroup;
            p.priority = s.priority;
            p.spatialBlend = s.spatialBlend;
            p.rolloffMode = s.rolloffMode;
            p.minDistance = s.minDistance;
            p.maxDistance = s.maxDistance;
            p.spread = s.spread;
            p.dopplerLevel = 0f;
            p.reverbZoneMix = s.reverbZoneMix;
            p.panStereo = s.panStereo;
            p.bypassEffects = s.bypassEffects;
            p.bypassListenerEffects = s.bypassListenerEffects;
            p.bypassReverbZones = s.bypassReverbZones;
            p.ignoreListenerPause = s.ignoreListenerPause;
            p.ignoreListenerVolume = s.ignoreListenerVolume;
            p.spatialize = s.spatialize;
            p.spatializePostEffects = s.spatializePostEffects;
            p.velocityUpdateMode = s.velocityUpdateMode;
            try {
                if (s.rolloffMode == AudioRolloffMode.Custom) p.SetCustomCurve(AudioSourceCurveType.CustomRolloff, s.GetCustomCurve(AudioSourceCurveType.CustomRolloff));
                foreach (var ct in new[] { AudioSourceCurveType.SpatialBlend, AudioSourceCurveType.ReverbZoneMix, AudioSourceCurveType.Spread }) {
                    var c = s.GetCustomCurve(ct);
                    if (c != null && c.length > 1) p.SetCustomCurve(ct, c);
                }
            } catch { }
        }

        static void CopyFilter(Behaviour from, Behaviour to) {
            to.enabled = from.enabled;
            var lp = from as AudioLowPassFilter;
            if (lp != null) { var d = (AudioLowPassFilter)to; d.cutoffFrequency = lp.cutoffFrequency; d.lowpassResonanceQ = lp.lowpassResonanceQ; return; }
            var hp = from as AudioHighPassFilter;
            if (hp != null) { var d = (AudioHighPassFilter)to; d.cutoffFrequency = hp.cutoffFrequency; d.highpassResonanceQ = hp.highpassResonanceQ; return; }
            var rv = from as AudioReverbFilter;
            if (rv != null) {
                var d = (AudioReverbFilter)to;
                d.reverbPreset = rv.reverbPreset;
                if (rv.reverbPreset != AudioReverbPreset.User) return;
            }
            foreach (var pi in from.GetType().GetProperties(BindingFlags.Public | BindingFlags.Instance | BindingFlags.DeclaredOnly)) {
                if (!pi.CanRead || !pi.CanWrite || pi.Name == "reverbPreset") continue;
                try { pi.SetValue(to, pi.GetValue(from, null), null); } catch { }
            }
        }

        internal void SyncFilters() {
            for (int i = 0; i < FilterPairs.Count; i++) {
                var a = FilterPairs[i].Key; var b = FilterPairs[i].Value;
                if (a == null || b == null) continue;
                if (b.enabled != a.enabled) b.enabled = a.enabled;
                var lp = a as AudioLowPassFilter;
                if (lp != null) { var d = (AudioLowPassFilter)b; d.cutoffFrequency = lp.cutoffFrequency; d.lowpassResonanceQ = lp.lowpassResonanceQ; continue; }
                var hp = a as AudioHighPassFilter;
                if (hp != null) { var d = (AudioHighPassFilter)b; d.cutoffFrequency = hp.cutoffFrequency; }
            }
        }

        internal bool ProxyPlaying() {
            for (int i = 0; i < Main.Count; i++) if ((Main[i] != null && Main[i].isPlaying) || (Shot[i] != null && Shot[i].isPlaying)) return true;
            return false;
        }

        internal void StopProxies(bool shots) {
            for (int i = 0; i < Main.Count; i++) {
                if (Main[i] != null && Main[i].isPlaying) Main[i].Stop();
                if (shots && Shot[i] != null && Shot[i].isPlaying) { Shot[i].Stop(); }
            }
            if (shots) ShotUntil = 0f;
        }

        void OnDestroy() {
            if (ProxyGo != null) Destroy(ProxyGo);
        }
    }

    // Split-screen sound:
    //  (a) the global mixer LowPassCutoff ("under a roof") is written by ONE owner in split;
    //  (b) nearest-listener for 3D emitters (hysteresis + crossfade with mirror sources);
    //  (c) occlusion rays go to the nearest seat's camera;
    //  (d) the same sound started twice by the second seat's dual-run is played once;
    //  (h) SplitAudioMode = Nearest | Primary.
    // New sounds (Play / PlayOneShot / PlayDelayed / PlayScheduled / PlayClipAtPoint) pick their seat the moment they
    // start, so even a short sound never starts from the wrong seat.
    public sealed partial class CampaignInputBridge {
        ConfigEntry<SplitAudioMode> splitAudioMode;
        static bool audioNearestLive, audioLiveLogged;
        static Transform audioEar1, audioEar2;
        readonly List<SeatSpatializer> spatials = new List<SeatSpatializer>();
        float spatialScanAt, listenerScanAt, spatialLogAt;
        AudioListener cachedListener;
        int spatialSwitchLog;

        static readonly FieldInfo PamCurrent = AccessTools.Field(typeof(PlayerAudioManager), "currentCutoff");
        static readonly FieldInfo PamLastHit = AccessTools.Field(typeof(PlayerAudioManager), "lastHit");
        static readonly FieldInfo PamRayDist = AccessTools.Field(typeof(PlayerAudioManager), "maxCutoffRayDistance");
        static readonly FieldInfo OcclListener = AccessTools.Field(typeof(AudioSourceOcclusion), "_listener");

        // Roof filter state (one writer in split).
        bool roofHeld, roofHit1, roofHit2, roofLastHit, roofHasTarget, roofPendingActive, roofPendingValue;
        float roofPendingSince;
        const float RoofDebounce = 0.4f;
        float roofFrom, roofTo, roofT, roofValue;
        PlayerAudioManager roofPam;

        void BindSplitAudioMix(Harmony hooks, BindingFlags flags) {
            var t = typeof(CampaignInputBridge);
            var upd = AccessTools.DeclaredMethod(typeof(PlayerAudioManager), "Update");
            if (upd != null) hooks.Patch(upd, prefix: new HarmonyMethod(t.GetMethod(nameof(RoofUpdatePrefix), flags)));
            else gateNotes.Add("split audio: PlayerAudioManager.Update missing");
            var occ = AccessTools.DeclaredMethod(typeof(AudioSourceOcclusion), "LateUpdate");
            if (occ != null && OcclListener != null) hooks.Patch(occ, prefix: new HarmonyMethod(t.GetMethod(nameof(OcclusionPrefix), flags)));
            else gateNotes.Add("split audio: AudioSourceOcclusion.LateUpdate/_listener missing");
            var dedup = new HarmonyMethod(t.GetMethod(nameof(DedupManagerPrefix), flags));
            foreach (var name in new[] { "PlayAudioWithKey", "PlayAudioWithClip", "PlayAudioFromThePlayer", "PlayAudioFromOtherPlayer" }) {
                var m = AccessTools.DeclaredMethod(typeof(AudioManager), name);
                if (m != null) hooks.Patch(m, prefix: dedup); else gateNotes.Add("split audio: AudioManager." + name + " missing");
            }
            try {
                var mic = AccessTools.DeclaredMethod(typeof(Dissonance.Audio.Capture.BasicMicrophoneCapture), "StartCapture");
                if (mic != null) hooks.Patch(mic, prefix: new HarmonyMethod(t.GetMethod(nameof(MicStartPrefix), flags)));
                else gateNotes.Add("split audio: BasicMicrophoneCapture.StartCapture missing");
            } catch (Exception ex) { gateNotes.Add("split audio: mic hook failed: " + ex.Message); }
            try { BindSplitAudioSeats(hooks, flags); } catch (Exception ex) { gateNotes.Add("seat audio: " + ex.Message); }
            int hooked = 0;
            try {
                var shot = AccessTools.Method(typeof(AudioSource), "PlayOneShotHelper", new[] { typeof(AudioSource), typeof(AudioClip), typeof(float) });
                if (shot != null) { hooks.Patch(shot, prefix: new HarmonyMethod(t.GetMethod(nameof(OneShotHelperPrefix), flags))); hooked++; }
                else {
                    var pub = AccessTools.DeclaredMethod(typeof(AudioSource), "PlayOneShot", new[] { typeof(AudioClip), typeof(float) });
                    if (pub != null) hooks.Patch(pub, prefix: new HarmonyMethod(t.GetMethod(nameof(DedupOneShotPrefix), flags)));
                    gateNotes.Add("split audio: PlayOneShotHelper missing (dedup only)");
                }
            } catch (Exception ex) { gateNotes.Add("split audio: one-shot hook failed: " + ex.Message); }
            try {
                var play = AccessTools.Method(typeof(AudioSource), "PlayHelper", new[] { typeof(AudioSource), typeof(ulong) });
                if (play != null) {
                    hooks.Patch(play, prefix: new HarmonyMethod(t.GetMethod(nameof(PlayHelperPrefix), flags)), postfix: new HarmonyMethod(t.GetMethod(nameof(PlayHelperPostfix), flags)));
                    hooked++;
                } else gateNotes.Add("split audio: AudioSource.PlayHelper missing");
                var playD = AccessTools.Method(typeof(AudioSource), "Play", new[] { typeof(double) });
                if (playD != null) {
                    hooks.Patch(playD, prefix: new HarmonyMethod(t.GetMethod(nameof(PlayDelayPrefix), flags)), postfix: new HarmonyMethod(t.GetMethod(nameof(PlayDelayPostfix), flags)));
                    hooked++;
                } else gateNotes.Add("split audio: AudioSource.Play(double) missing");
                var stop = AccessTools.Method(typeof(AudioSource), "Stop", new[] { typeof(bool) });
                if (stop != null) { hooks.Patch(stop, postfix: new HarmonyMethod(t.GetMethod(nameof(StopPostfix), flags))); hooked++; }
                else gateNotes.Add("split audio: AudioSource.Stop(bool) missing");
            } catch (Exception ex) { gateNotes.Add("split audio: play hooks failed: " + ex.Message); }
            Logger.LogInfo("Split audio: " + hooked + "/4 AudioSource start/stop hooks.");
        }

        SplitAudioMode AudioMode {
            get {
                if (splitAudioMode == null)
                    splitAudioMode = Config.Bind("CampaignInput", "SplitAudioMode", SplitAudioMode.Nearest,
                        "Split-screen sound. Nearest: every 3D sound is heard from the seat closest to it (like split-screen in big engines). Primary: stock, everything from the first seat's camera.");
                return splitAudioMode.Value;
            }
        }

        // ---------- (a) roof low-pass ----------
        static bool RoofUpdatePrefix() => !SplitView.Present;

        void UpdateRoofFilter(FirstPersonController native, FirstPersonController other, float dt) {
            if (!SplitView.Present || native == null) {
                if (roofHeld) {
                    roofHeld = false;
                    // Make stock re-evaluate on its next Update (it only tweens on a change of its own flag).
                    if (roofPam != null && PamLastHit != null && roofPam.playerCamera != null) {
                        float dist = PamRayDist == null ? 3f : (float)PamRayDist.GetValue(roofPam);
                        bool hit = Physics.Raycast(new Ray(roofPam.playerCamera.transform.position, Vector3.up), dist);
                        PamLastHit.SetValue(roofPam, !hit);
                        if (PamCurrent != null) PamCurrent.SetValue(roofPam, roofValue);
                    }
                    Logger.LogInfo("Split audio: roof filter back to stock (single owner).");
                }
                return;
            }
            var pam = native.GetComponent<PlayerAudioManager>();
            if (pam == null || pam.audioMixer == null || pam.playerCamera == null) return;
            if (!ReferenceEquals(pam, roofPam)) { roofPam = pam; roofHasTarget = false; }
            if (!roofHeld) {
                roofHeld = true;
                pam.audioMixer.GetFloat("LowPassCutoff", out roofValue);
                roofHasTarget = false;
                Logger.LogInfo("Split audio: roof filter has one writer (" + AudioMode + " mode).");
            }
            float rd = PamRayDist == null ? 3f : (float)PamRayDist.GetValue(pam);
            roofHit1 = Physics.Raycast(new Ray(pam.playerCamera.transform.position, Vector3.up), rd);
            var opam = other == null ? null : other.GetComponent<PlayerAudioManager>();
            var ocam = opam != null && opam.playerCamera != null ? opam.playerCamera : other != null ? other.playerCamera : null;
            roofHit2 = ocam != null && Physics.Raycast(new Ray(ocam.transform.position, Vector3.up), rd);
            // Nearest: muffle only when BOTH are under a roof (the mixer is shared; muffling the player who is
            // outside sounds wrong). Primary: stock behaviour of the first seat.
            bool hitNow = AudioMode == SplitAudioMode.Nearest ? roofHit1 && roofHit2 : roofHit1;
            float target = hitNow ? pam.cutoffWhenHit : pam.cutoffWhenClear;
            // Debounce: in a moving car the up-ray of a seated camera grazes the roof edge and flips every few
            // frames; with two seats (Nearest = both) that toggled the muffle 1000/10000 Hz audibly. A new state
            // has to hold for a moment before the filter follows it.
            bool roofSwitch = !roofHasTarget;
            if (roofHasTarget && hitNow != roofLastHit) {
                if (!roofPendingActive || roofPendingValue != hitNow) { roofPendingActive = true; roofPendingValue = hitNow; roofPendingSince = Time.unscaledTime; }
                if (Time.unscaledTime - roofPendingSince >= RoofDebounce) roofSwitch = true;
            } else roofPendingActive = false;
            if (roofSwitch) {
                roofPendingActive = false;
                roofHasTarget = true; roofLastHit = hitNow;
                roofFrom = roofValue; roofTo = target; roofT = 0f;
                Logger.LogInfo("Split audio: roof cutoff -> " + target.ToString("F0") + " Hz (seat1 roof=" + roofHit1 + ", seat2 roof=" + roofHit2 + ").");
            }
            if (roofT < 1f) {
                float dur = Mathf.Max(0.05f, pam.transitionDuration);
                roofT = Mathf.Min(1f, roofT + dt / dur);
                float e = 1f - (1f - roofT) * (1f - roofT);
                roofValue = Mathf.Lerp(roofFrom, roofTo, e);
                pam.audioMixer.SetFloat("LowPassCutoff", roofValue);
                if (PamCurrent != null) PamCurrent.SetValue(pam, roofValue);
            }
        }

        // ---------- (f) Dissonance in split ----------
        // Both players share one room and one microphone: no transmission and no voice activation in split. The
        // capture start is skipped (stock retries quietly, no error spam on PCs without a microphone) and the local
        // voice is muted; both are restored when the split ends.
        static bool micBlocked;
        bool voiceHeld, voiceWasMuted;
        static bool MicStartPrefix() => !micBlocked;

        void UpdateSplitVoice() {
            bool want = SplitView.Present;
            if (want == voiceHeld) return;
            var gm = GameplayManager.Instance;
            Dissonance.DissonanceComms comms = null;
            try { comms = gm != null ? gm.GetDissonanceComms() : null; } catch { }
            if (comms == null) comms = UnityEngine.Object.FindObjectOfType<Dissonance.DissonanceComms>();
            if (want && comms == null) return;
            voiceHeld = want;
            micBlocked = want;
            try {
                if (comms != null) {
                    if (want) { voiceWasMuted = comms.IsMuted; comms.IsMuted = true; }
                    else comms.IsMuted = voiceWasMuted;
                    comms.ResetMicrophoneCapture();
                }
                Logger.LogInfo("Split audio: voice chat " + (want ? "muted, microphone capture paused (one room, one speaker)." : "restored."));
            } catch (Exception ex) { WarnOnce("Split voice toggle failed: " + ex.Message); }
        }

        // ---------- ears ----------
        void ResolveEars(out FirstPersonController native, out FirstPersonController other) {
            native = null; other = null;
            audioEar1 = null; audioEar2 = null;
            if (!SplitView.Present || !TwoSplitActors(out var a, out var b)) return;
            native = FindNativePlayer(NetworkManager.Singleton);
            if (native == null) return;
            other = ReferenceEquals(native, a) ? b : ReferenceEquals(native, b) ? a : null;
            float now = Time.unscaledTime;
            if (cachedListener == null || !cachedListener.isActiveAndEnabled || now >= listenerScanAt) {
                listenerScanAt = now + 1f;
                cachedListener = null;
                foreach (var l in UnityEngine.Object.FindObjectsOfType<AudioListener>()) if (l.isActiveAndEnabled) { cachedListener = l; break; }
            }
            audioEar1 = cachedListener != null ? cachedListener.transform : native.playerCamera != null ? native.playerCamera.transform : native.transform;
            if (other != null) audioEar2 = other.playerCamera != null ? other.playerCamera.transform : other.transform;
        }

        // ---------- (b) nearest listener ----------
        void UpdateSplitAudioMix() {
            float dt = Mathf.Min(0.1f, Time.unscaledDeltaTime);
            UpdateSplitVoice();
            ResolveEars(out var native, out var other);
            UpdateRoofFilter(native, other, dt);
            bool live = SplitView.Present && SplitView.Active && !SplitView.Suspended && audioEar1 != null && audioEar2 != null &&
                AudioMode == SplitAudioMode.Nearest;
            audioNearestLive = live;
            if (live != audioLiveLogged) {
                audioLiveLogged = live;
                Logger.LogInfo("Split audio: nearest-listener " + (live ? "on (mirror proxy)" : "off (sounds from the first seat, stock 3D)") + ".");
            }
            float now = Time.unscaledTime;
            if (live && now >= spatialScanAt) { spatialScanAt = now + 0.5f; ScanSpatials(); }
            if (spatials.Count == 0) return;
            float step = dt / 0.3f;
            for (int i = spatials.Count - 1; i >= 0; i--) {
                var sp = spatials[i];
                if (sp == null) { spatials.RemoveAt(i); continue; }
                if (!live) { FadeOutSpatial(sp, step); continue; }
                StepSpatial(sp, step, sp.NeedSnap && !AnyPlaying(sp), now);
                sp.NeedSnap = false;
            }
        }

        void FadeOutSpatial(SeatSpatializer sp, float step) {
            sp.Seat = 0;
            if (sp.W > 0f) {
                sp.W = Mathf.Max(0f, sp.W - step);
                if (audioEar1 != null && audioEar2 != null) PlaceProxy(sp);
                for (int k = 0; k < sp.Main.Count; k++) if (sp.Main[k] != null && k < sp.Sources.Count && sp.Sources[k] != null) sp.Main[k].volume = sp.Sources[k].volume * sp.W;
                sp.SetGains(1f - sp.W, 1f - sp.W);
                return;
            }
            if (sp.ProxyGo != null) sp.StopProxies(!(audioEar1 != null && audioEar2 != null) || !sp.ShotBusy);
            sp.SetGains(1f, 1f);
            if (sp.enabled && (sp.AtUnity || !AnyPlaying(sp))) { sp.enabled = false; sp.SnapGains(1f, 1f); }
        }

        void StepSpatial(SeatSpatializer sp, float step, bool snap, float now) {
            if (audioEar1 == null || audioEar2 == null) return;
            Vector3 p = sp.transform.position;
            Vector3 e1 = audioEar1.position, e2 = audioEar2.position;
            float d1 = Vector3.Distance(p, e1), d2 = Vector3.Distance(p, e2);
            float gap = Vector3.Distance(e1, e2);
            int prev = sp.Seat;
            // Seats standing together (< 2 m) keep the stock 3D mix. A sound that is just starting takes the nearer
            // seat outright; a playing one switches with hysteresis 0.85 plus a 0.75 m margin.
            if (gap < 2f) sp.Seat = 0;
            else if (snap) sp.Seat = d2 < d1 ? 1 : 0;
            else if (sp.Seat == 0 && d2 < 0.85f * d1 - 0.75f) sp.Seat = 1;
            else if (sp.Seat == 1 && d1 < 0.85f * d2 - 0.75f) sp.Seat = 0;
            if (Verbose && prev != sp.Seat && !snap && spatialSwitchLog < 40 && now - spatialLogAt > 1f && AnyPlaying(sp)) {
                spatialSwitchLog++; spatialLogAt = now;
                Logger.LogInfo("Split audio: '" + sp.name + "' now heard from seat " + (sp.Seat + 1) + " (d1=" + d1.ToString("F1") + " d2=" + d2.ToString("F1") + ").");
            }
            sp.W = snap ? sp.Seat : Mathf.MoveTowards(sp.W, sp.Seat, step);
            StepProxy(sp, snap);
        }

        void StepProxy(SeatSpatializer sp, bool snap) {
            if (sp.W <= 0f) {
                if (sp.ProxyGo != null) {
                    bool shots = sp.ShotBusy;
                    if (shots) { PlaceProxy(sp); SyncProxies(sp); }
                    else sp.StopProxies(true);
                }
                if (snap && !sp.enabled) sp.SnapGains(1f, 1f);
                sp.SetGains(1f, 1f);
                if (sp.enabled && (sp.AtUnity || !AnyPlaying(sp))) { sp.enabled = false; sp.SnapGains(1f, 1f); }
                return;
            }
            float g = 1f - sp.W;
            if (!sp.enabled) { sp.SnapGains(snap ? g : 1f, snap ? g : 1f); sp.enabled = true; }
            else if (snap) sp.SnapGains(g, g);
            sp.EnsureProxies();
            PlaceProxy(sp);
            SyncProxies(sp);
            sp.SetGains(g, g);
        }

        static void PlaceProxy(SeatSpatializer sp) {
            if (sp.ProxyGo == null || audioEar1 == null || audioEar2 == null) return;
            var q = audioEar1.rotation * Quaternion.Inverse(audioEar2.rotation);
            sp.ProxyGo.transform.SetPositionAndRotation(audioEar1.position + q * (sp.transform.position - audioEar2.position), q * sp.transform.rotation);
        }

        static void SyncProxies(SeatSpatializer sp) {
            sp.SyncFilters();
            for (int i = 0; i < sp.Sources.Count && i < sp.Main.Count; i++) {
                var s = sp.Sources[i]; var pm = sp.Main[i]; var ps = sp.Shot[i];
                if (pm == null || ps == null) continue;
                if (s == null || !s.isActiveAndEnabled) {
                    if (pm.isPlaying) pm.Stop();
                    if (ps.isPlaying) ps.Stop();
                    continue;
                }
                pm.mute = s.mute; ps.mute = s.mute;
                pm.volume = s.volume * sp.W; ps.volume = s.volume;
                pm.pitch = s.pitch; ps.pitch = s.pitch;
                pm.loop = s.loop;
                if (pm.spatialBlend != s.spatialBlend) { pm.spatialBlend = s.spatialBlend; ps.spatialBlend = s.spatialBlend; }
                if (pm.minDistance != s.minDistance || pm.maxDistance != s.maxDistance || pm.rolloffMode != s.rolloffMode) {
                    SeatSpatializer.CopySettings(s, pm); SeatSpatializer.CopySettings(s, ps);
                }
                if (pm.outputAudioMixerGroup != s.outputAudioMixerGroup) { pm.outputAudioMixerGroup = s.outputAudioMixerGroup; ps.outputAudioMixerGroup = s.outputAudioMixerGroup; }
                var clip = s.clip;
                bool playing = s.isPlaying;
                int ts = playing && clip != null ? s.timeSamples : 0;
                bool main = playing && clip != null && (ts > 0 || sp.MainHint[i]);
                if (!playing || ts > 0) sp.MainHint[i] = false;
                if (main && sp.W > 0f) {
                    if (pm.clip != clip) { if (pm.isPlaying) pm.Stop(); pm.clip = clip; }
                    if (!pm.isPlaying) {
                        pm.timeSamples = Mathf.Clamp(ts, 0, Mathf.Max(0, clip.samples - 1));
                        pm.Play();
                    } else {
                        int d = Mathf.Abs(pm.timeSamples - ts);
                        int tol = Mathf.Max(256, (int)(clip.frequency * 0.03f));
                        if (d > tol && d < clip.samples - tol) pm.timeSamples = ts;
                    }
                } else if (pm.isPlaying) pm.Stop();
            }
        }

        static bool AnyPlaying(SeatSpatializer sp) {
            foreach (var s in sp.Sources) if (s != null && s.isPlaying) return true;
            return false;
        }

        static bool Wrappable(AudioSource s) {
            if (s == null || s.spatialBlend <= 0.01f) return false;
            var go = s.gameObject;
            if (go.GetComponent<AudioListener>() != null || go.GetComponent<SeatProxyMarker>() != null) return false;
            // Unity runs an OnAudioFilterRead component for only ONE AudioSource of its GameObject (and logs an error):
            // the other originals there would never be faded and would play twice (original + mirror). Such objects
            // (the car, a few props) stay stock and are heard from the first seat.
            return go.GetComponents<AudioSource>().Length <= 1;
        }

        SeatSpatializer EnsureSpatial(AudioSource s, out bool isNew) {
            isNew = false;
            if (!Wrappable(s)) return null;
            var go = s.gameObject;
            var sp = go.GetComponent<SeatSpatializer>();
            if (sp == null) {
                sp = go.AddComponent<SeatSpatializer>();
                sp.enabled = false;
                sp.NeedSnap = true;
                spatials.Add(sp);
                isNew = true;
            } else if (!spatials.Contains(sp)) spatials.Add(sp);
            if (!sp.Sources.Contains(s)) sp.AddSource(s);
            return sp;
        }

        void ScanSpatials() {
            int added = 0;
            foreach (var s in UnityEngine.Object.FindObjectsOfType<AudioSource>()) {
                if (s == null) continue;
                var known = s.GetComponent<SeatSpatializer>();
                if (known != null && known.Sources.Contains(s)) { if (!spatials.Contains(known)) spatials.Add(known); continue; }
                if (EnsureSpatial(s, out bool isNew) != null && isNew) added++;
            }
            if (added > 0 && spatials.Count == added) Logger.LogInfo("Split audio: " + added + " 3D emitters follow the nearest seat.");
        }

        // ---------- start/stop hooks (2.3: a sound starts from the right seat) ----------
        static void PlayHelperPrefix(AudioSource source, out bool __state) {
            __state = source != null && source.isPlaying;
        }

        static void PlayHelperPostfix(AudioSource source, bool __state) => OnSourceStarted(source, __state);
        static void PlayDelayPrefix(AudioSource __instance, out bool __state) { __state = __instance != null && __instance.isPlaying; }
        static void PlayDelayPostfix(AudioSource __instance, bool __state) => OnSourceStarted(__instance, __state);

        static void OnSourceStarted(AudioSource source, bool wasPlaying) {
            try {
                if (!audioNearestLive || self == null || source == null || !Wrappable(source)) return;
                var sp = self.EnsureSpatial(source, out _);
                if (sp == null) return;
                int idx = sp.Sources.IndexOf(source);
                if (idx >= 0) sp.MainHint[idx] = true;
                bool snap = !wasPlaying && !sp.ProxyPlaying() && !AnyPlayingExcept(sp, source);
                self.StepSpatial(sp, 0f, snap, Time.unscaledTime);
                sp.NeedSnap = false;
            } catch (Exception ex) { self?.WarnOnce("Split audio play hook: " + ex.Message); }
        }

        static bool AnyPlayingExcept(SeatSpatializer sp, AudioSource except) {
            foreach (var s in sp.Sources) if (s != null && !ReferenceEquals(s, except) && s.isPlaying) return true;
            return false;
        }

        static void StopPostfix(AudioSource __instance, bool stopOneShots) {
            try {
                if (__instance == null) return;
                var sp = __instance.GetComponent<SeatSpatializer>();
                if (sp == null || sp.ProxyGo == null) return;
                int idx = sp.Sources.IndexOf(__instance);
                if (idx < 0 || idx >= sp.Main.Count) return;
                if (sp.Main[idx] != null && sp.Main[idx].isPlaying) sp.Main[idx].Stop();
                if (stopOneShots && sp.Shot[idx] != null && sp.Shot[idx].isPlaying) sp.Shot[idx].Stop();
                sp.MainHint[idx] = false;
            } catch { }
        }

        static bool OneShotHelperPrefix(AudioSource source, AudioClip clip, float volumeScale) {
            if (!SplitView.Present || source == null || clip == null) return true;
            if (source.GetComponent<SeatProxyMarker>() != null) return true;
            long key = ((long)source.GetInstanceID() << 32) ^ (uint)clip.GetInstanceID();
            if (SuppressDuplicate(key, clip.name)) return false;
            try {
                if (!audioNearestLive || self == null || !Wrappable(source)) return true;
                var sp = self.EnsureSpatial(source, out _);
                if (sp == null) return true;
                bool idle = !AnyPlaying(sp) && !sp.ProxyPlaying();
                self.StepSpatial(sp, 0f, idle, Time.unscaledTime);
                sp.NeedSnap = false;
                if (sp.Seat != 1) return true;
                sp.EnsureProxies();
                PlaceProxy(sp);
                int idx = sp.Sources.IndexOf(source);
                if (idx < 0 || idx >= sp.Shot.Count || sp.Shot[idx] == null) return true;
                var ps = sp.Shot[idx];
                ps.volume = source.volume; ps.pitch = source.pitch; ps.mute = source.mute;
                ps.PlayOneShot(clip, volumeScale);
                float len = clip.length / Mathf.Max(0.05f, Mathf.Abs(source.pitch));
                sp.ShotUntil = Mathf.Max(sp.ShotUntil, Time.unscaledTime + len + 0.1f);
                return false;
            } catch (Exception ex) { self?.WarnOnce("Split audio one-shot hook: " + ex.Message); return true; }
        }

        // ---------- (c) occlusion ----------
        static void OcclusionPrefix(AudioSourceOcclusion __instance) {
            if (OcclListener == null || __instance == null) return;
            var cur = OcclListener.GetValue(__instance) as Transform;
            if (!audioNearestLive || audioEar1 == null || audioEar2 == null) {
                // Hand stock its Camera.main listener back after split.
                if (cur != null && audioEar2 != null && ReferenceEquals(cur, audioEar2)) OcclListener.SetValue(__instance, null);
                return;
            }
            var sp = __instance.GetComponent<SeatSpatializer>();
            int seat;
            if (sp != null) seat = sp.Seat;
            else {
                var p = __instance.transform.position;
                seat = (p - audioEar2.position).sqrMagnitude < (p - audioEar1.position).sqrMagnitude ? 1 : 0;
            }
            var want = seat == 1 ? audioEar2 : audioEar1;
            if (!ReferenceEquals(cur, want)) OcclListener.SetValue(__instance, want);
        }

        // ---------- (d) dual-run dedup ----------
        struct LastPlay { internal float T; internal bool Scoped; }
        static readonly Dictionary<long, LastPlay> lastPlays = new Dictionary<long, LastPlay>();
        static int dedupCount; static float dedupLogAt;

        static bool DualScope => InSecondaryScope || npcDualRunning;

        static bool SuppressDuplicate(long key, string what) {
            if (!SplitView.Present) return false;
            bool scoped = DualScope;
            float now = Time.realtimeSinceStartup;
            if (lastPlays.TryGetValue(key, out var last) && now - last.T < 0.15f && last.Scoped != scoped) {
                dedupCount++;
                if (Verbose && now - dedupLogAt > 2f) { dedupLogAt = now; self?.Logger.LogInfo("Duplicate sound suppressed: " + what + " (total " + dedupCount + ")."); }
                return true;
            }
            if (lastPlays.Count > 512) lastPlays.Clear();
            lastPlays[key] = new LastPlay { T = now, Scoped = scoped };
            return false;
        }

        static bool DedupManagerPrefix(AudioManager __instance, MethodBase __originalMethod, object[] __args) {
            try {
                if (!SplitView.Present || __args == null || __args.Length == 0) return true;
                // Keyed by the sound itself (key string or clip), not the entry point: a dual-run may reach the same key
                // through PlayAudioWithKey on one seat and PlayAudioFromThePlayer on the other.
                int h = 17;
                string what = null;
                for (int i = 0; i < __args.Length && i < 2; i++) {
                    var a = __args[i];
                    if (a == null || a is float || a is bool) continue;
                    if (a is string s) { h = h * 31 + s.GetHashCode(); what = what == null ? s : what + "/" + s; }
                    else if (a is AudioManager.Audio au) { h = h * 31 + (au.audioClip != null ? au.audioClip.GetInstanceID() : au.GetHashCode()); what = au.audioClip != null ? au.audioClip.name : "clip"; }
                }
                long key = ((long)(__instance == null ? 0 : __instance.GetInstanceID()) << 32) ^ (uint)h ^ (1L << 62);
                if (what == null) return true;
                return !SuppressDuplicate(key, what);
            } catch { return true; }
        }

        static bool DedupOneShotPrefix(AudioSource __instance, AudioClip clip) {
            if (!SplitView.Present || __instance == null || clip == null) return true;
            long key = ((long)__instance.GetInstanceID() << 32) ^ (uint)clip.GetInstanceID();
            return !SuppressDuplicate(key, clip.name);
        }

    }
}
