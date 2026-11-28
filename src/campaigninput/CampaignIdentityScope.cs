using System.Collections.Generic;
using System.Reflection;
using UnityEngine;

namespace ScratchCreek.LocalCoop {
    // While the secondary seat's own code runs (its Update, its coroutine steps, its seat/pickup calls) every
    // stock "who is the local player" source has to agree on that seat: the survivor record (GetPlayerData),
    // InteractionHandler.Instance, FirstPersonController.localPlayer and GameplayManager.localFirstPersonController
    // (chapter scripts read the last one for scripted looks, speed overrides and forward nudges).
    // Every swap is stored per Enter in a frame and restored in LIFO order, so nesting is exact.
    public sealed partial class CampaignInputBridge {
        static readonly FieldInfo GmLocalFpcField = typeof(GameplayManager).GetField("localFirstPersonController",
            BindingFlags.Instance | BindingFlags.NonPublic | BindingFlags.Public);

        // Chapter scripts also read GameplayManager.localPlayerCamera (dark parsonage: the blur filters faded when the
        // local survivor gets out of bed), so it follows the seat as well.
        static readonly FieldInfo GmLocalCameraField = typeof(GameplayManager).GetField("localPlayerCamera",
            BindingFlags.Instance | BindingFlags.NonPublic | BindingFlags.Public);
        struct GmLocal { internal GameplayManager Gm; internal FirstPersonController Saved; internal bool Swapped; internal Camera SavedCam; internal bool CamSwapped; }
        struct SecondaryFrame { internal InstanceScope Instance; internal LocalSwap Local; internal GmLocal Gm; internal NpcSwap Npc; }

        static readonly Stack<SecondaryFrame> secondaryFrames = new Stack<SecondaryFrame>();
        // The chapter's own SetupPlayers pass runs with the stock single-local-player statics: its
        // PlayerSetupComplete reads InteractionHandler.Instance's camera and would otherwise take the secondary one.
        static bool suppressSecondaryFrame;
        static Transform frameActor;
        static InteractionHandler frameHandler;
        static FirstPersonController frameFpc;

        static GmLocal EnterGmLocal(GameplayManager gm, FirstPersonController fpc) {
            var scope = new GmLocal { Gm = gm };
            if (gm == null || fpc == null || GmLocalFpcField == null) return scope;
            scope.Saved = GmLocalFpcField.GetValue(gm) as FirstPersonController;
            if (ReferenceEquals(scope.Saved, fpc)) return scope;
            GmLocalFpcField.SetValue(gm, fpc);
            scope.Swapped = true;
            if (GmLocalCameraField != null && GmLocalCameraField.FieldType == typeof(Camera) && fpc.playerCamera != null) {
                scope.SavedCam = GmLocalCameraField.GetValue(gm) as Camera;
                if (scope.SavedCam != null && !ReferenceEquals(scope.SavedCam, fpc.playerCamera)) {
                    GmLocalCameraField.SetValue(gm, fpc.playerCamera);
                    scope.CamSwapped = true;
                }
            }
            return scope;
        }

        static void ExitGmLocal(GmLocal scope) {
            if (scope.Swapped && scope.Gm != null && GmLocalFpcField != null) GmLocalFpcField.SetValue(scope.Gm, scope.Saved);
            if (scope.CamSwapped && scope.Gm != null && GmLocalCameraField != null) GmLocalCameraField.SetValue(scope.Gm, scope.SavedCam);
        }

        static SecondaryFrame OpenSecondaryFrame() {
            var frame = default(SecondaryFrame);
            if (suppressSecondaryFrame || !SplitView.Present || !IsPlayableSurvivor(secondaryRecord.survivor)) return frame;
            var gm = GameplayManager.Instance;
            var actor = SecondaryActor(gm);
            if (actor == null) return frame;
            if (!ReferenceEquals(actor, frameActor) || frameHandler == null || frameFpc == null) {
                frameActor = actor;
                frameHandler = actor.GetComponent<InteractionHandler>();
                frameFpc = actor.GetComponent<FirstPersonController>();
            }
            if (frameHandler != null) frame.Instance = EnterInstanceScope(frameHandler);
            if (frameFpc != null) { frame.Local = SwapLocalPlayer(frameFpc); frame.Gm = EnterGmLocal(gm, frameFpc); frame.Npc = EnterNpcSeat(frameFpc); }
            return frame;
        }

        static void CloseSecondaryFrame(SecondaryFrame frame) {
            try { ExitNpcSeat(frame.Npc); ExitGmLocal(frame.Gm); }
            finally {
                try { RestoreLocalPlayer(frame.Local); }
                finally { ExitInstanceScope(frame.Instance); }
            }
        }
    }
}
