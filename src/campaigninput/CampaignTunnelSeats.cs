using System;
using System.Collections.Generic;
using System.Reflection;
using HarmonyLib;
using UnityEngine;

namespace ScratchCreek.LocalCoop {
    // Tunnel toggles switch a whole underground section on or off (its floor included) and fade in a black fog and
    // sky when "the local player" walks through them. Stock does that per machine, so each player has the section
    // exactly while they are in it. Here both seats share one world: whoever passed a toggle last decided for both,
    // so a player walking back up while the other was still underground pulled the floor out from under them.
    // In split-screen the section stays on while ANY seat is inside, and each camera gets the fog/sky of its own seat.
    // Toggles fired outside a trigger (a respawn resets the tunnel) still apply to both seats, as in stock.
    public sealed partial class CampaignInputBridge {
        static readonly FieldInfo TunnelEnableField = AccessTools.Field(typeof(TunnelToggle), "enableTunnel");
        static readonly FieldInfo TunnelParentField = AccessTools.Field(typeof(TunnelToggle), "tunnelParent");
        static readonly FieldInfo TunnelBlackSkyField = AccessTools.Field(typeof(TunnelToggle), "blackSkybox");
        static readonly FieldInfo TunnelFogField = AccessTools.Field(typeof(TunnelToggle), "iFogDensity");
        static readonly FieldInfo TunnelFogColorField = AccessTools.Field(typeof(TunnelToggle), "iFogColor");
        static readonly FieldInfo TunnelSkyField = AccessTools.Field(typeof(TunnelToggle), "iSkybox");
        const float TunnelFogDensity = 0.1f, TunnelFade = 1f;

        sealed class TunnelSeats {
            internal GameObject Parent;
            internal readonly bool[] In = new bool[2];
            // Fog/sky of each seat: a seat that has not passed a toggle yet keeps the scene's own (outside) look, even
            // when the section happens to be on at scene start.
            internal readonly bool[] FogIn = new bool[2];
            internal readonly float[] Since = { -10f, -10f };
            internal TunnelToggle Last;
        }
        static readonly Dictionary<int, TunnelSeats> tunnelSeats = new Dictionary<int, TunnelSeats>();
        static FirstPersonController tunnelTriggerFpc;
        static TunnelSeats tunnelSplit;
        static readonly Camera[] tunnelCams = new Camera[2];
        static bool tunnelHooked, tunnelSaved;
        static float tunnelSavedDensity; static Color tunnelSavedColor; static Material tunnelSavedSky;

        void BindTunnelSeats(Harmony hooks, BindingFlags flags) {
            var enter = AccessTools.DeclaredMethod(typeof(TunnelToggle), "OnTriggerEnter");
            var sim = AccessTools.DeclaredMethod(typeof(TunnelToggle), "Simulate");
            if (enter == null || sim == null || TunnelEnableField == null || TunnelParentField == null) {
                gateNotes.Add("tunnel seats: TunnelToggle members missing");
                return;
            }
            hooks.Patch(enter, prefix: new HarmonyMethod(typeof(CampaignInputBridge).GetMethod(nameof(TunnelEnterPrefix), flags)),
                finalizer: new HarmonyMethod(typeof(CampaignInputBridge).GetMethod(nameof(TunnelEnterFinalizer), flags)));
            hooks.Patch(sim, prefix: new HarmonyMethod(typeof(CampaignInputBridge).GetMethod(nameof(TunnelSimulatePrefix), flags)),
                postfix: new HarmonyMethod(typeof(CampaignInputBridge).GetMethod(nameof(TunnelSimulatePostfix), flags)));
        }

        static void TunnelEnterPrefix(Collider __0) {
            tunnelTriggerFpc = __0 == null ? null : __0.GetComponentInParent<FirstPersonController>();
        }

        static Exception TunnelEnterFinalizer(Exception __exception) {
            tunnelTriggerFpc = null;
            return __exception;
        }

        static void TunnelSimulatePrefix(TunnelToggle __instance, out bool __state) {
            __state = false;
            try {
                var parent = TunnelParentField.GetValue(__instance) as GameObject;
                __state = parent != null && parent.activeSelf;
            } catch { }
        }

        static void TunnelSimulatePostfix(TunnelToggle __instance, bool __state) {
            try {
                if (!SplitView.Present) { tunnelSplit = null; return; }
                var parent = TunnelParentField.GetValue(__instance) as GameObject;
                if (parent == null) return;
                bool enable = (bool)TunnelEnableField.GetValue(__instance);
                var gm = GameplayManager.Instance;
                int seat = -1;
                if (tunnelTriggerFpc != null && gm != null) {
                    var second = SecondaryActor(gm);
                    seat = second != null && ReferenceEquals(tunnelTriggerFpc.transform, second) ? 1 : 0;
                }
                int key = parent.GetInstanceID();
                if (!tunnelSeats.TryGetValue(key, out var s) || s.Parent == null) {
                    s = new TunnelSeats { Parent = parent };
                    s.In[0] = s.In[1] = __state;
                    tunnelSeats[key] = s;
                }
                float now = Time.time;
                for (int i = 0; i < 2; i++) {
                    if (seat >= 0 && seat != i) continue;
                    if (s.FogIn[i] != enable) s.Since[i] = now;
                    s.In[i] = enable;
                    s.FogIn[i] = enable;
                }
                s.Last = __instance;
                bool any = s.In[0] || s.In[1];
                if (parent.activeSelf != any) parent.SetActive(any);
                if (gm != null) ResolveTunnelCams(gm);
                bool differ = s.FogIn[0] != s.FogIn[1];
                if (differ) {
                    if (!tunnelHooked) { tunnelHooked = true; Camera.onPreCull += TunnelPreCull; Camera.onPostRender += TunnelPostRender; }
                    if (tunnelSplit != s) self?.Logger.LogInfo("Tunnel seats: " + (s.FogIn[0] ? "first" : "second") + " seat underground, the other above - '" + parent.name + "' on=" + any + ", fog/sky per camera.");
                    tunnelSplit = s;
                } else if (tunnelSplit == s) {
                    tunnelSplit = null;
                    self?.Logger.LogInfo("Tunnel seats: both seats " + (enable ? "underground" : "above") + " - '" + parent.name + "' on=" + any + ", fog/sky as stock.");
                }
                self?.Logger.LogInfo("Tunnel toggle '" + __instance.name + "' (enable=" + enable + ") by " + (seat < 0 ? "both seats" : seat == 1 ? "second seat" : "first seat") + " -> '" + parent.name + "' on=" + any + ".");
            } catch (Exception ex) { self?.WarnOnce("Tunnel seats failed: " + ex.Message); }
        }

        static void ResolveTunnelCams(GameplayManager gm) {
            var second = SecondaryActor(gm);
            Transform first = null;
            if (gm.marcusTransfrom != null && !ReferenceEquals(gm.marcusTransfrom, second)) first = gm.marcusTransfrom;
            else if (gm.tessaTransfrom != null && !ReferenceEquals(gm.tessaTransfrom, second)) first = gm.tessaTransfrom;
            var f = first == null ? null : first.GetComponent<FirstPersonController>();
            var t = second == null ? null : second.GetComponent<FirstPersonController>();
            tunnelCams[0] = f == null ? null : f.playerCamera;
            tunnelCams[1] = t == null ? null : t.playerCamera;
        }

        static void TunnelPreCull(Camera cam) {
            var s = tunnelSplit;
            if (s == null || cam == null || cam.cameraType != CameraType.Game) return;
            if (s.Parent == null || s.Last == null || !SplitView.Present) { tunnelSplit = null; return; }
            int seat = cam == tunnelCams[0] ? 0 : cam == tunnelCams[1] ? 1 : -1;
            if (seat < 0) return;
            if (!tunnelSaved) {
                tunnelSaved = true;
                tunnelSavedDensity = RenderSettings.fogDensity; tunnelSavedColor = RenderSettings.fogColor; tunnelSavedSky = RenderSettings.skybox;
            }
            float outDensity = TunnelFogField != null ? (float)TunnelFogField.GetValue(s.Last) : tunnelSavedDensity;
            Color outColor = TunnelFogColorField != null ? (Color)TunnelFogColorField.GetValue(s.Last) : tunnelSavedColor;
            var outSky = TunnelSkyField != null ? TunnelSkyField.GetValue(s.Last) as Material : tunnelSavedSky;
            var inSky = TunnelBlackSkyField != null ? TunnelBlackSkyField.GetValue(s.Last) as Material : tunnelSavedSky;
            float k = Mathf.Clamp01((Time.time - s.Since[seat]) / TunnelFade);
            bool inside = s.FogIn[seat];
            float fromD = inside ? outDensity : TunnelFogDensity, toD = inside ? TunnelFogDensity : outDensity;
            Color fromC = inside ? outColor : Color.black, toC = inside ? Color.black : outColor;
            RenderSettings.fogDensity = Mathf.Lerp(fromD, toD, k);
            RenderSettings.fogColor = Color.Lerp(fromC, toC, k);
            RenderSettings.skybox = inside ? inSky : outSky;
        }

        static void TunnelPostRender(Camera cam) {
            if (!tunnelSaved) return;
            tunnelSaved = false;
            RenderSettings.fogDensity = tunnelSavedDensity; RenderSettings.fogColor = tunnelSavedColor; RenderSettings.skybox = tunnelSavedSky;
        }
    }
}
