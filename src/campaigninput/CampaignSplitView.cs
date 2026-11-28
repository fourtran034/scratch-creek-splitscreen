using System;
using System.Collections.Generic;
using System.Reflection;
using Unity.Netcode;
using UnityEngine;

namespace ScratchCreek.LocalCoop {
    // Split-screen HUD placement and the primary interaction ray.
    //
    // The stock HUD is a single full-screen canvas: the crosshair, its interaction circle and the
    // controls prompt all live at the geometric centre of the window, which is the seam between the
    // two viewports. The primary camera must also cast from the centre of its own viewport instead
    // of the centre of the window. Both are scoped to the split so menus and solo scenes keep stock
    // behaviour.
    public sealed partial class CampaignInputBridge {
        static string lastPrimaryTargetLog; static float lastPrimaryTargetAt;
        static readonly BindingFlags HudPrivate = BindingFlags.Instance | BindingFlags.NonPublic;
        static readonly FieldInfo UiDotField = typeof(UIManager).GetField("interationDot", HudPrivate);
        static readonly FieldInfo UiCircleField = typeof(UIManager).GetField("interationCircle", HudPrivate);
        static readonly FieldInfo UiControlsField = typeof(UIManager).GetField("controlsText", HudPrivate);
        static readonly FieldInfo UiControlsShadowField = typeof(UIManager).GetField("controlsTextShadow", HudPrivate);

        internal static class SplitView {
            internal static bool Active;
            internal static bool Present;
            internal static bool Suspended;
        }

        sealed class HudShift {
            internal RectTransform Rect;
            internal Vector2 AnchorMin, AnchorMax, AnchoredPosition, OffsetMin, OffsetMax;
        }

        readonly List<HudShift> hudShifts = new List<HudShift>();
        UIManager hudOwner;
        bool hudShifted;
        int splitLogFrame = -1;

        // Split is live only when the rig has given both survivor roles distinct spawned actors and
        // both of their cameras are rendering. A disabled camera means a scripted moment, peephole
        // or cutscene: the rig gives the live camera the whole window and the HUD goes back to stock.
        bool TwoSplitActors(out FirstPersonController first, out FirstPersonController second) {
            first = null; second = null;
            var nm = NetworkManager.Singleton;
            var gm = GameplayManager.Instance;
            if (nm == null || gm == null || !nm.IsListening || !gm.IsSpawned) return false;
            var a = gm.marcusTransfrom;
            var b = gm.tessaTransfrom;
            if (a == null || b == null || a == b) return false;
            first = a.GetComponent<FirstPersonController>();
            second = b.GetComponent<FirstPersonController>();
            return first != null && second != null && first != second && first.IsSpawned && second.IsSpawned;
        }

        static bool CameraRendering(FirstPersonController actor) =>
            actor != null && actor.playerCamera != null && actor.playerCamera.enabled && actor.playerCamera.gameObject.activeInHierarchy;

        void UpdateSplitView() {
            bool actors = TwoSplitActors(out var first, out var second);
            SplitView.Present = actors;
            if (actors) CacheSecondaryRecord();
            UpdateSecondarySetup(actors);
            // A seat looking at its phone has its movement locked by stock, but the split stays: the phone sits on that
            // seat's half and the other seat keeps playing (stock: each survivor's phone is on their own screen).
            bool phoneOpen = PhoneIsOpen(Core.Types.Static<PhoneManager>.instance);
            // A seat reading a book is paused by stock; the book sits on that seat's half and the other seat keeps playing.
            var reader = actors ? BookReader(first, second) : null;
            bool firstReads = reader != null && ReferenceEquals(reader, first), secondReads = reader != null && ReferenceEquals(reader, second);
            // Stock pauses a controller for scripted beats too (SetPauseForSeconds while peeing, peephole, phone):
            // both cameras keep rendering, so only the real pause menu (full-screen UI) suspends the split.
            bool menuPaused = PauseMenuOpen();
            // Chapter 6 dream: the dreamer's controller and camera are off (stock), the dream scene's own camera is on their half.
            bool dreamFirst = actors && Dreaming(first), dreamSecond = actors && Dreaming(second);
            // Peephole: the peeper's camera is off (stock), the door's peephole camera is on their half (SecondaryRig).
            bool peepFirst = actors && PeepingActor(first), peepSecond = actors && PeepingActor(second);
            if (peepFirst) dreamFirst = true;
            if (peepSecond) dreamSecond = true;
            bool canControlFirst = first != null && (first.CanMove || first.GetCurrentSeat() != null || phoneOpen || firstReads || dreamFirst);
            bool canControlSecond = second != null && (second.CanMove || second.GetCurrentSeat() != null || phoneOpen || secondReads || dreamSecond);
            bool live = actors && (CameraRendering(first) || dreamFirst) && (CameraRendering(second) || dreamSecond) &&
                (!first.IsPlayerPaused() || firstReads || !menuPaused) && (!second.IsPlayerPaused() || secondReads || !menuPaused) && canControlFirst && canControlSecond;
            if (!actors) secondCrosshairHidden = false;
            SplitView.Suspended = actors && !live;
            if (live != SplitView.Active && splitLogFrame != Time.frameCount) {
                splitLogFrame = Time.frameCount;
                SplitView.Active = live;
                Logger.LogInfo("Split viewport " + (live ? "active: HUD at 0.25, primary ray from its own camera." : "inactive: stock centre HUD restored."));
                if (live) {
                    var host = PlayerData.GetHost(); var client = PlayerData.GetClient();
                    Logger.LogInfo("Gate view: host=" + host.clientID + "/" + host.survivor + " client=" + client.clientID + "/" + client.survivor + " name=" + client.name + ".");
                }
            }
            ApplyHud(live);
            UpdateSeatViews(actors, first, second);
            UpdateDreamViews();
            UpdateColliderFor(actors);
        }

        static bool PauseMenuOpen() {
            try { var pm = Core.Types.Static<PauseMenuManager>.instance; return pm != null && pm.IsPaused(); } catch { return false; }
        }

        void ApplyHud(bool live) {
            var ui = UIManager.Instance;
            if (ui == null) { if (hudShifted) RestoreHud(); return; }
            if (!live) {
                if (hudShifted) RestoreHud();
                return;
            }
            if (hudShifted && ReferenceEquals(ui, hudOwner)) return;
            if (hudShifted) RestoreHud();
            hudOwner = ui;
            hudShifts.Clear();
            ShiftHudParent(UiDotField == null ? null : UiDotField.GetValue(ui) as GameObject);
            ShiftHudParent(UiCircleField == null ? null : UiCircleField.GetValue(ui) as GameObject);
            ShiftHudObject(UiControlsField == null ? null : UiControlsField.GetValue(ui) as Component);
            ShiftHudObject(UiControlsShadowField == null ? null : UiControlsShadowField.GetValue(ui) as Component);
            hudShifted = hudShifts.Count > 0;
            if (!hudShifted) Logger.LogWarning("Split HUD: no stock crosshair/prompt objects found; primary HUD stays centred.");
        }

        // Dot and circle are children of a zero-size "Crosshair Circle" holder. Anchoring the
        // children inside that holder cannot move them; the holder itself must move.
        void ShiftHudParent(GameObject go) {
            if (go == null) return;
            var parent = go.transform.parent as RectTransform;
            if (parent == null) { ShiftHudObject(go); return; }
            for (int i = 0; i < hudShifts.Count; i++) if (ReferenceEquals(hudShifts[i].Rect, parent)) return;
            ShiftHudRect(parent);
        }

        void ShiftHudObject(GameObject go) {
            if (go == null) return;
            var rect = go.GetComponent<RectTransform>();
            ShiftHudRect(rect);
        }

        void ShiftHudRect(RectTransform rect) {
            if (rect == null || rect.parent == null) return;
            var parent = rect.parent as RectTransform;
            var saved = new HudShift {
                Rect = rect,
                AnchorMin = rect.anchorMin, AnchorMax = rect.anchorMax,
                AnchoredPosition = rect.anchoredPosition,
                OffsetMin = rect.offsetMin, OffsetMax = rect.offsetMax
            };
            hudShifts.Add(saved);
            if (Mathf.Abs(rect.anchorMin.x - rect.anchorMax.x) < 0.001f) {
                rect.anchorMin = new Vector2(rect.anchorMin.x - 0.25f, rect.anchorMin.y);
                rect.anchorMax = new Vector2(rect.anchorMax.x - 0.25f, rect.anchorMax.y);
            } else {
                float delta = parent == null ? Screen.width * 0.25f : parent.rect.width * 0.25f;
                rect.offsetMin = new Vector2(rect.offsetMin.x - delta, rect.offsetMin.y);
                rect.offsetMax = new Vector2(rect.offsetMax.x - delta, rect.offsetMax.y);
            }
            Logger.LogInfo("Split HUD move: " + Path(rect) + " parent=" + (parent == null ? "<none>" : Path(parent)) +
                " anchors=" + saved.AnchorMin + ".." + saved.AnchorMax + " pos=" + saved.AnchoredPosition +
                " -> anchors=" + rect.anchorMin + ".." + rect.anchorMax);
        }

        void ShiftHudObject(Component component) {
            if (component != null) ShiftHudObject(component.gameObject);
        }

        static string Path(Transform t) {
            var parts = new List<string>();
            for (int i = 0; t != null && i < 8; i++, t = t.parent) parts.Add(t.name);
            parts.Reverse();
            return string.Join("/", parts);
        }

        void RestoreHud() {
            for (int i = hudShifts.Count - 1; i >= 0; i--) {
                var s = hudShifts[i];
                if (s.Rect == null) continue;
                s.Rect.anchorMin = s.AnchorMin;
                s.Rect.anchorMax = s.AnchorMax;
                s.Rect.anchoredPosition = s.AnchoredPosition;
                s.Rect.offsetMin = s.OffsetMin;
                s.Rect.offsetMax = s.OffsetMax;
            }
            hudShifts.Clear();
            hudShifted = false;
            hudOwner = null;
            Logger.LogInfo("Split HUD restored to stock positions.");
        }

        static bool IsPrimaryHandler(InteractionHandler handler) {
            if (self == null || handler == null || handler != PrimaryInstance) return false;
            var primary = FindNativePlayer(NetworkManager.Singleton);
            return primary != null && primary.GetComponent<InteractionHandler>() == handler;
        }

        // Stock casts from Screen.width/2, Screen.height/2 - the left edge of the right viewport.
        // Cast from the centre of the primary camera's own rect while the split is live.
        static void PickForPrimary(InteractionHandler handler, bool bypass) {
            var camera = CameraField == null ? null : CameraField.GetValue(handler) as Camera;
            if (camera == null) return;
            var ray = camera.ViewportPointToRay(new Vector3(0.5f, 0.5f, 0f));
            if (RayField != null) RayField.SetValue(handler, ray);
            var mask = MaskField == null ? (LayerMask)(-1) : (LayerMask)MaskField.GetValue(handler);
            var controller = handler.firstPersonController;
            Interactable chosen = null;
            if (Physics.Raycast(ray, out var hit, float.PositiveInfinity, mask, QueryTriggerInteraction.Ignore)) {
                hit.collider.TryGetComponent<Interactable>(out var candidate);
                bool near = candidate != null && Vector3.Distance(hit.collider.gameObject.transform.position, handler.transform.position) < candidate.interactableDistance;
                bool sitting = controller != null && controller.IsPlayerSitting() && candidate != null && !candidate.interactableWhileSitting;
                // Stock leaves the current selection untouched in this case (no else branch); clearing it
                // here dropped the seat prompt while the sitter looked at a non-sitting interactable.
                if (near && sitting) return;
                if (near) chosen = candidate;
            }
            var current = SelectedField == null ? null : SelectedField.GetValue(handler) as Interactable;
            if (chosen == null && current == null) return;
            if (chosen == current && !bypass) return;
            SetSelectedMethod?.Invoke(handler, new object[] { chosen });
            if (chosen != null && self != null && (chosen.name != lastPrimaryTargetLog || Time.unscaledTime - lastPrimaryTargetAt > 3f)) {
                // Two colliders under the crosshair can alternate every frame; one line per target is enough.
                if (Verbose && Time.unscaledTime - lastPrimaryTargetAt > 1f) self.Logger.LogInfo("Marcus target from left viewport: " + chosen.name + " (" + chosen.GetType().Name + ").");
                lastPrimaryTargetLog = chosen.name; lastPrimaryTargetAt = Time.unscaledTime;
            }
        }
    }
}
