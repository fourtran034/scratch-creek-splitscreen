using System;
using System.Collections.Generic;
using System.Reflection;
using HarmonyLib;
using UnityEngine;
using UnityEngine.InputSystem;
using UnityEngine.Rendering;
using UnityEngine.SceneManagement;
using Object = UnityEngine.Object;

namespace ScratchCreek.LocalCoop {
    // Chapter 6 (ParsonageDark): Marcus falls asleep and walks through a dream while Tessa stays awake in the house.
    // Stock loads a "Dream" scene additively on Marcus's machine, makes it the active scene and switches off the whole
    // parsonage there (Tessa's machine keeps it). In one window both have to run at once:
    //  - the parsonage stays on (it is Tessa's world); each camera draws only its own world: the dream camera skips the
    //    parsonage terrain/objects and its moonlight, the other cameras skip the dream, and the parsonage's fog/sky/
    //    ambient are put back for them while they render;
    //  - the dream player (a plain FirstPersonMovement/Look reading the legacy Input of the whole machine) is driven by
    //    the dreamer's own seat devices instead of the other seat's keyboard and mouse;
    //  - the chapter keeps treating the parsonage as "the" scene (rig, second-seat setup), not the overlay.
    public sealed partial class CampaignInputBridge {
        static readonly FieldInfo MarcusInDreamField = AccessTools.Field(typeof(GameplayManagerParsonageDark), "marcusInDream");
        // True from the moment stock puts Marcus to sleep (controller/camera off, half a second before the dream scene
        // loads) until he is back.
        internal static bool DreamOverlay() {
            var gm = GameplayManager.Instance as GameplayManagerParsonageDark;
            if (gm == null) return false;
            if (SceneManager.GetActiveScene().name == "Dream" || SceneManager.GetSceneByName("Dream").isLoaded) return true;
            try { return MarcusInDreamField != null && (bool)MarcusInDreamField.GetValue(gm); } catch { return false; }
        }

        // The scene the chapter lives in (the gameplay manager's), also while an additive overlay is the active scene.
        internal static UnityEngine.SceneManagement.Scene StoryScene() {
            var a = SceneManager.GetActiveScene();
            if (a.name == "Dream") {
                var gm = GameplayManager.Instance;
                if (gm != null && gm.gameObject.scene.isLoaded) return gm.gameObject.scene;
            }
            return a;
        }

        static bool Dreaming(FirstPersonController actor) {
            if (actor == null || !DreamOverlay()) return false;
            var gm = GameplayManager.Instance;
            return gm != null && gm.marcusTransfrom != null && actor.transform == gm.marcusTransfrom;
        }

        // ---- binding ----
        void BindDreamSplit(Harmony hooks, BindingFlags flags) {
            var dark = typeof(GameplayManagerParsonageDark);
            var loaded = AccessTools.DeclaredMethod(dark, "OnDreamSceneLoaded");
            if (loaded != null) hooks.Patch(loaded, prefix: new HarmonyMethod(typeof(CampaignInputBridge).GetMethod(nameof(DreamLoadedPrefix), flags)));
            else gateNotes.Add("dream: OnDreamSceneLoaded missing");
            var disable = AccessTools.DeclaredMethod(dark, "DisableMainSceneObjects");
            if (disable != null) hooks.Patch(disable, prefix: new HarmonyMethod(typeof(CampaignInputBridge).GetMethod(nameof(DisableMainScenePrefix), flags)));
            else gateNotes.Add("dream: DisableMainSceneObjects missing");
            // Tessa walking out of the room turns Marcus's dream to day: an RPC whose body is Marcus's. Reached from her
            // trigger (her scope) it must still run for Marcus.
            AsSurvivor(hooks, flags, dark, "SwitchDreamToSummerRpc", Survivor.Marcus, fromEitherSeat: true);
            // Tessa drinking water wakes Marcus 8 s later from a coroutine started in her scope (so it runs as her).
            AsSurvivor(hooks, flags, dark, "GetMarcusOutOfDreamRpc", Survivor.Marcus, fromEitherSeat: true);
            AsSurvivor(hooks, flags, dark, "ResubscribeAfterMarcusBathroomDeath", Survivor.Marcus, fromEitherSeat: true);
            // Tessa's own half of the reset after a death (her triggers) runs in her scope.
            AsSurvivor(hooks, flags, dark, "ResubscribeAfterDeathRpc", Survivor.Tessa, alsoNative: true);

            var move = AccessTools.DeclaredMethod(typeof(FirstPersonMovement), "FixedUpdate");
            if (move != null) hooks.Patch(move, prefix: new HarmonyMethod(typeof(CampaignInputBridge).GetMethod(nameof(DreamMovePrefix), flags)));
            var look = AccessTools.DeclaredMethod(typeof(FirstPersonLook), "Update");
            if (look != null) hooks.Patch(look, prefix: new HarmonyMethod(typeof(CampaignInputBridge).GetMethod(nameof(DreamLookPrefix), flags)));
            var jumpLate = AccessTools.DeclaredMethod(typeof(Jump), "LateUpdate");
            if (jumpLate != null) hooks.Patch(jumpLate, prefix: new HarmonyMethod(typeof(CampaignInputBridge).GetMethod(nameof(DreamKeysPrefix), flags)));
            var crouchLate = AccessTools.DeclaredMethod(typeof(Crouch), "LateUpdate");
            if (crouchLate != null) hooks.Patch(crouchLate, prefix: new HarmonyMethod(typeof(CampaignInputBridge).GetMethod(nameof(DreamKeysPrefix), flags)));
        }

        static bool DreamSplitOn(Component c) => c != null && SplitView.Present && c.gameObject.scene.name == "Dream";

        static bool DisableMainScenePrefix() {
            if (!SplitView.Present) return true;
            self?.Logger.LogInfo("Dream: the parsonage stays on for the other seat; each camera draws its own world.");
            return false;
        }

        // ---- per-camera worlds ----
        struct RenderState {
            internal Material Skybox; internal bool Fog; internal Color FogColor; internal FogMode FogMode; internal float FogDensity, FogStart, FogEnd;
            internal AmbientMode AmbientMode; internal Color AmbientLight, AmbientSky, AmbientEquator, AmbientGround; internal float AmbientIntensity;
            internal SphericalHarmonicsL2 AmbientProbe; internal Light Sun;
            internal static RenderState Capture() => new RenderState {
                Skybox = RenderSettings.skybox, Fog = RenderSettings.fog, FogColor = RenderSettings.fogColor, FogMode = RenderSettings.fogMode,
                FogDensity = RenderSettings.fogDensity, FogStart = RenderSettings.fogStartDistance, FogEnd = RenderSettings.fogEndDistance,
                AmbientMode = RenderSettings.ambientMode, AmbientLight = RenderSettings.ambientLight, AmbientSky = RenderSettings.ambientSkyColor,
                AmbientEquator = RenderSettings.ambientEquatorColor, AmbientGround = RenderSettings.ambientGroundColor,
                AmbientIntensity = RenderSettings.ambientIntensity, AmbientProbe = RenderSettings.ambientProbe, Sun = RenderSettings.sun
            };
            internal void Apply() {
                RenderSettings.skybox = Skybox; RenderSettings.fog = Fog; RenderSettings.fogColor = FogColor; RenderSettings.fogMode = FogMode;
                RenderSettings.fogDensity = FogDensity; RenderSettings.fogStartDistance = FogStart; RenderSettings.fogEndDistance = FogEnd;
                RenderSettings.ambientMode = AmbientMode; RenderSettings.ambientLight = AmbientLight; RenderSettings.ambientSkyColor = AmbientSky;
                RenderSettings.ambientEquatorColor = AmbientEquator; RenderSettings.ambientGroundColor = AmbientGround;
                RenderSettings.ambientIntensity = AmbientIntensity; RenderSettings.ambientProbe = AmbientProbe; RenderSettings.sun = Sun;
            }
        }

        static RenderState worldRender, dreamRenderSaved;
        static bool worldRenderCaptured, dreamHooked, dreamViewsOn;
        static Renderer[] worldNear = new Renderer[0], dreamRenderers = new Renderer[0];
        static bool[] worldNearNatural = new bool[0], dreamRenderersNatural = new bool[0];
        static Terrain[] worldTerrains = new Terrain[0], dreamTerrains = new Terrain[0];
        static bool[] worldTerrainNatural = new bool[0], dreamTerrainNatural = new bool[0];
        static Light[] worldSuns = new Light[0], dreamSuns = new Light[0];
        static bool[] worldSunNatural = new bool[0], dreamSunNatural = new bool[0];
        static Camera viewCameraActive; static int viewModeActive; // 1 = dream camera rendering, 2 = world camera rendering
        float dreamNextCollect;

        static void DreamLoadedPrefix(UnityEngine.SceneManagement.Scene __0) {
            if (__0.name != "Dream") return;
            // Still the parsonage's lighting: SetActiveScene(Dream) inside the original switches it to the dream's.
            worldRender = RenderState.Capture();
            worldRenderCaptured = true;
        }

        void UpdateDreamViews() {
            try {
                if (viewModeActive != 0) DreamPostRender(viewCameraActive); // a camera that never finished rendering
                bool want = SplitView.Present && DreamOverlay() && worldRenderCaptured;
                if (!want) { if (dreamViewsOn) StopDreamViews(); return; }
                if (!dreamViewsOn || Time.unscaledTime >= dreamNextCollect) { CollectDreamViews(); dreamNextCollect = Time.unscaledTime + 3f; }
                if (!dreamViewsOn) {
                    dreamViewsOn = true;
                    if (!dreamHooked) { dreamHooked = true; Camera.onPreCull += DreamPreCull; Camera.onPostRender += DreamPostRender; }
                    Logger.LogInfo("Dream views on: dream camera " + worldNear.Length + " parsonage renderers + " + worldTerrains.Length + " terrains hidden, other cameras "
                        + dreamRenderers.Length + " dream renderers + " + dreamTerrains.Length + " terrains hidden; suns " + worldSuns.Length + "/" + dreamSuns.Length + ".");
                }
            } catch (Exception ex) { WarnOnce("Dream views failed: " + ex.Message); }
        }

        void StopDreamViews() {
            dreamViewsOn = false;
            worldRenderCaptured = false;
            worldNear = new Renderer[0]; dreamRenderers = new Renderer[0];
            worldTerrains = new Terrain[0]; dreamTerrains = new Terrain[0];
            worldSuns = new Light[0]; dreamSuns = new Light[0];
            Logger.LogInfo("Dream views off.");
        }

        void CollectDreamViews() {
            var gm = GameplayManager.Instance;
            if (gm == null) return;
            var world = gm.gameObject.scene;
            var dream = SceneManager.GetSceneByName("Dream");
            if (!world.isLoaded || !dream.isLoaded) return;
            Vector3 dreamAt = Vector3.zero; bool haveDreamAt = false;
            foreach (var c in Camera.allCameras) if (c != null && c.gameObject.scene == dream) { dreamAt = c.transform.position; haveDreamAt = true; break; }
            if (!haveDreamAt) foreach (var r in dream.GetRootGameObjects()) { dreamAt = r.transform.position; break; }
            var near = new List<Renderer>();
            var worldTerr = new List<Terrain>(); var worldLights = new List<Light>();
            foreach (var root in world.GetRootGameObjects()) {
                foreach (var r in root.GetComponentsInChildren<Renderer>(true)) if (r != null && r.bounds.SqrDistance(dreamAt) < 1500f * 1500f) near.Add(r);
                worldTerr.AddRange(root.GetComponentsInChildren<Terrain>(true));
                foreach (var l in root.GetComponentsInChildren<Light>(true)) if (l != null && l.type == LightType.Directional) worldLights.Add(l);
            }
            var dreamR = new List<Renderer>(); var dreamTerr = new List<Terrain>(); var dreamLights = new List<Light>();
            foreach (var root in dream.GetRootGameObjects()) {
                dreamR.AddRange(root.GetComponentsInChildren<Renderer>(true));
                dreamTerr.AddRange(root.GetComponentsInChildren<Terrain>(true));
                foreach (var l in root.GetComponentsInChildren<Light>(true)) if (l != null && l.type == LightType.Directional) dreamLights.Add(l);
            }
            worldNear = near.ToArray(); worldNearNatural = new bool[worldNear.Length];
            worldTerrains = worldTerr.ToArray(); worldTerrainNatural = new bool[worldTerrains.Length];
            worldSuns = worldLights.ToArray(); worldSunNatural = new bool[worldSuns.Length];
            dreamRenderers = dreamR.ToArray(); dreamRenderersNatural = new bool[dreamRenderers.Length];
            dreamTerrains = dreamTerr.ToArray(); dreamTerrainNatural = new bool[dreamTerrains.Length];
            dreamSuns = dreamLights.ToArray(); dreamSunNatural = new bool[dreamSuns.Length];
        }

        static void HideRenderers(Renderer[] list, bool[] natural) {
            for (int i = 0; i < list.Length; i++) { var r = list[i]; if (r == null) continue; natural[i] = r.forceRenderingOff; r.forceRenderingOff = true; }
        }
        static void RestoreRenderers(Renderer[] list, bool[] natural) {
            for (int i = 0; i < list.Length; i++) { var r = list[i]; if (r != null) r.forceRenderingOff = natural[i]; }
        }
        static void HideTerrains(Terrain[] list, bool[] natural) {
            for (int i = 0; i < list.Length; i++) { var t = list[i]; if (t == null) continue; natural[i] = t.drawHeightmap; t.drawHeightmap = false; t.drawTreesAndFoliage = false; }
        }
        static void RestoreTerrains(Terrain[] list, bool[] natural) {
            for (int i = 0; i < list.Length; i++) { var t = list[i]; if (t == null) continue; t.drawHeightmap = natural[i]; t.drawTreesAndFoliage = true; }
        }
        static void HideLights(Light[] list, bool[] natural) {
            for (int i = 0; i < list.Length; i++) { var l = list[i]; if (l == null) continue; natural[i] = l.enabled; l.enabled = false; }
        }
        static void RestoreLights(Light[] list, bool[] natural) {
            for (int i = 0; i < list.Length; i++) { var l = list[i]; if (l != null) l.enabled = natural[i]; }
        }

        static void DreamPreCull(Camera cam) {
            if (!dreamViewsOn || cam == null || cam.cameraType != CameraType.Game || viewModeActive != 0) return;
            if (cam.gameObject.scene.name == "Dream") {
                HideRenderers(worldNear, worldNearNatural); HideTerrains(worldTerrains, worldTerrainNatural); HideLights(worldSuns, worldSunNatural);
                viewCameraActive = cam; viewModeActive = 1;
            } else if ((cam.cullingMask & 1) != 0 && cam.targetTexture == null) {
                HideRenderers(dreamRenderers, dreamRenderersNatural); HideTerrains(dreamTerrains, dreamTerrainNatural); HideLights(dreamSuns, dreamSunNatural);
                dreamRenderSaved = RenderState.Capture();
                worldRender.Apply();
                viewCameraActive = cam; viewModeActive = 2;
            }
        }

        static void DreamPostRender(Camera cam) {
            if (viewModeActive == 0 || (cam != null && !ReferenceEquals(cam, viewCameraActive))) return;
            if (viewModeActive == 1) {
                RestoreRenderers(worldNear, worldNearNatural); RestoreTerrains(worldTerrains, worldTerrainNatural); RestoreLights(worldSuns, worldSunNatural);
            } else {
                RestoreRenderers(dreamRenderers, dreamRenderersNatural); RestoreTerrains(dreamTerrains, dreamTerrainNatural); RestoreLights(dreamSuns, dreamSunNatural);
                dreamRenderSaved.Apply();
            }
            viewModeActive = 0; viewCameraActive = null;
        }

        // ---- dream player input from the dreamer's own seat ----
        static readonly FieldInfo DreamBodyField = AccessTools.Field(typeof(FirstPersonMovement), "rigidbody");
        static readonly FieldInfo DreamWalkedField = AccessTools.Field(typeof(FirstPersonMovement), "distanceWalked");
        static readonly FieldInfo DreamLastField = AccessTools.Field(typeof(FirstPersonMovement), "lastPosition");
        static readonly FieldInfo LookCharacterField = AccessTools.Field(typeof(FirstPersonLook), "character");
        static readonly FieldInfo LookVelocityField = AccessTools.Field(typeof(FirstPersonLook), "velocity");
        static readonly FieldInfo LookFrameField = AccessTools.Field(typeof(FirstPersonLook), "frameVelocity");

        PlayerInputActions DreamerActions() => nativeSeat == CampaignSeat.Marcus ? native : other;
        bool DreamerOnPad() => activeGamepadSeat == CampaignSeat.Marcus;

        static bool DreamMovePrefix(FirstPersonMovement __instance) {
            if (!DreamSplitOn(__instance) || self == null) return true;
            try {
                var actions = self.DreamerActions();
                var body = DreamBodyField?.GetValue(__instance) as Rigidbody;
                if (actions == null || body == null) return true;
                Vector2 move = Vector2.zero;
                try { move = actions.Player.Move.ReadValue<Vector2>(); } catch { }
                if (move.sqrMagnitude > 1f) move.Normalize();
                bool run = false;
                try { run = __instance.canRun && actions.Player.Sprint.IsPressed(); } catch { }
                float speed = __instance.speedOverrides.Count > 0 ? __instance.speedOverrides[__instance.speedOverrides.Count - 1]() : (run ? __instance.runSpeed : __instance.speed);
                body.linearVelocity = __instance.transform.rotation * new Vector3(move.x * speed, body.linearVelocity.y, move.y * speed);
                var now = body.position;
                if (DreamLastField != null && DreamWalkedField != null) {
                    var last = (Vector3)DreamLastField.GetValue(__instance);
                    var step = now - last; step.y = 0f;
                    DreamWalkedField.SetValue(__instance, (float)DreamWalkedField.GetValue(__instance) + step.magnitude);
                    DreamLastField.SetValue(__instance, now);
                }
                return false;
            } catch (Exception ex) { self.WarnOnce("Dream movement failed: " + ex.Message); return true; }
        }

        static bool DreamLookPrefix(FirstPersonLook __instance) {
            if (!DreamSplitOn(__instance) || self == null) return true;
            try {
                var actions = self.DreamerActions();
                var character = LookCharacterField?.GetValue(__instance) as Transform;
                if (actions == null || character == null || LookVelocityField == null || LookFrameField == null) return true;
                Vector2 look = Vector2.zero;
                try { look = actions.Player.Look.ReadValue<Vector2>(); } catch { }
                // Mouse: delta in pixels (legacy "Mouse X" is about a tenth of it). Pad: a stick, turned into degrees per frame.
                Vector2 axis = self.DreamerOnPad() ? look * (60f * Time.deltaTime) : look * 0.1f;
                var b = axis * __instance.sensitivity;
                var frame = (Vector2)LookFrameField.GetValue(__instance);
                var velocity = (Vector2)LookVelocityField.GetValue(__instance);
                frame = Vector2.Lerp(frame, b, 1f / __instance.smoothing);
                velocity += frame;
                velocity.y = Mathf.Clamp(velocity.y, -90f, 90f);
                LookFrameField.SetValue(__instance, frame);
                LookVelocityField.SetValue(__instance, velocity);
                __instance.transform.localRotation = Quaternion.AngleAxis(0f - velocity.y, Vector3.right);
                character.localRotation = Quaternion.AngleAxis(velocity.x, Vector3.up);
                return false;
            } catch (Exception ex) { self.WarnOnce("Dream look failed: " + ex.Message); return true; }
        }

        // Jump/crouch of the dream player read the machine's keyboard (the other seat's keys): off in split.
        static bool DreamKeysPrefix(Component __instance) => !DreamSplitOn(__instance);
    }
}
