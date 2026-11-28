using System;
using System.Reflection;
using HarmonyLib;
using UnityEngine;
using Object = UnityEngine.Object;

namespace ScratchCreek.LocalCoop {
    // Per-seat views of the world. Some stock scenes swap scenery for "the local player" only: while someone is in the
    // parsonage bathtub the real church is hidden and a stand-in seen through the bathroom window is shown. Stock runs
    // that on the bather's own machine; here both seats share one world, so the other seat would walk to a church that
    // is not there. In split-screen the real church stays in the world (colliders, triggers) and each camera draws its
    // own version: the bather sees the stand-in, the other seat sees the real one.
    public sealed partial class CampaignInputBridge {
        static readonly FieldInfo BathMainChurchField = AccessTools.Field(typeof(Bathtub), "mainChurch");
        static readonly FieldInfo BathSideChurchField = AccessTools.Field(typeof(Bathtub), "sideChurch");
        static Camera viewBatherCam;
        static Renderer[] viewMainRenderers, viewSideRenderers;
        static Collider[] viewSideColliders;
        static bool viewHooked;
        Bathtub viewBath; GameObject viewMain, viewSide;
        int viewSceneHandle = int.MinValue; float viewNextSearch;

        void UpdateSeatViews(bool actors, FirstPersonController first, FirstPersonController second) {
            try {
                int handle = UnityEngine.SceneManagement.SceneManager.GetActiveScene().handle;
                if (handle != viewSceneHandle) { ResetSeatViews(false); viewSceneHandle = handle; viewBath = null; viewNextSearch = 0f; }
                if (viewBath == null) {
                    if (Time.unscaledTime < viewNextSearch) return;
                    viewNextSearch = Time.unscaledTime + 5f;
                    viewBath = Object.FindObjectOfType<Bathtub>();
                    if (viewBath == null || BathMainChurchField == null || BathSideChurchField == null) { viewBath = null; return; }
                    viewMain = BathMainChurchField.GetValue(viewBath) as GameObject;
                    viewSide = BathSideChurchField.GetValue(viewBath) as GameObject;
                }
                if (viewMain == null || viewSide == null) return;
                FirstPersonController bather = null;
                if (actors) {
                    if (first != null && ReferenceEquals(first.GetCurrentSeat(), viewBath)) bather = first;
                    else if (second != null && ReferenceEquals(second.GetCurrentSeat(), viewBath)) bather = second;
                }
                if (bather != null && viewBatherCam == null && viewSide.activeSelf && !viewMain.activeSelf) {
                    viewMain.SetActive(true);
                    viewMainRenderers = viewMain.GetComponentsInChildren<Renderer>(true);
                    viewSideRenderers = viewSide.GetComponentsInChildren<Renderer>(true);
                    viewSideColliders = viewSide.GetComponentsInChildren<Collider>(true);
                    foreach (var c in viewSideColliders) if (c != null) c.enabled = false;
                    viewBatherCam = bather.playerCamera;
                    if (!viewHooked) { viewHooked = true; Camera.onPreCull += SeatViewPreCull; }
                    Logger.LogInfo("Seat view: bather " + bather.name + " sees the window church, the other seat the real one (" + viewMainRenderers.Length + "/" + viewSideRenderers.Length + " renderers).");
                } else if (viewBatherCam != null && (bather == null || !viewSide.activeSelf)) {
                    ResetSeatViews(true);
                }
            } catch (Exception ex) { WarnOnce("Seat views failed: " + ex.Message); }
        }

        void ResetSeatViews(bool log) {
            if (viewBatherCam == null && viewMainRenderers == null) return;
            if (viewMainRenderers != null) foreach (var r in viewMainRenderers) if (r != null) r.forceRenderingOff = false;
            if (viewSideRenderers != null) foreach (var r in viewSideRenderers) if (r != null) r.forceRenderingOff = false;
            if (viewSideColliders != null) foreach (var c in viewSideColliders) if (c != null) c.enabled = true;
            viewMainRenderers = null; viewSideRenderers = null; viewSideColliders = null; viewBatherCam = null;
            if (log) Logger.LogInfo("Seat view: bath left, church shown as stock.");
        }

        static void SeatViewPreCull(Camera cam) {
            if (viewBatherCam == null || cam == null || viewMainRenderers == null) return;
            if (cam.cameraType != CameraType.Game) return;
            bool bather = cam == viewBatherCam;
            for (int i = 0; i < viewMainRenderers.Length; i++) { var r = viewMainRenderers[i]; if (r != null) r.forceRenderingOff = bather; }
            for (int i = 0; i < viewSideRenderers.Length; i++) { var r = viewSideRenderers[i]; if (r != null) r.forceRenderingOff = !bather; }
        }
    }
}
