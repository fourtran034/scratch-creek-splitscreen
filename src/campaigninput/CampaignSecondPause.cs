using System;
using System.Reflection;
using HarmonyLib;
using UnityEngine;

namespace ScratchCreek.LocalCoop {
    // The stock pause menu listens to GameInput.Pause, i.e. the first seat's device only. The second seat opens and
    // closes the same menu with its own Pause binding (keyboard Esc / pad Start), exactly like a solo player.
    public sealed partial class CampaignInputBridge {
        static readonly MethodInfo PauseMenuToggleMethod = AccessTools.DeclaredMethod(typeof(PauseMenuManager), "GameInput_OnPause");
        static int stockPauseFrame = -1;
        static bool secondPauseRouting, secondPauseHooked;

        static bool StockPausePrefix() {
            if (!secondPauseRouting) stockPauseFrame = Time.frameCount;
            var gm = GameplayManager.Instance;
            if (JustClosedBook && gm != null && !gm.IsBookActive()) {
                self?.Logger.LogInfo("Pause ignored: it closed a book a moment ago.");
                return false;
            }
            return true;
        }

        void SecondSeatPauseInput() {
            try {
                if (!secondPauseHooked) {
                    secondPauseHooked = true;
                    if (PauseMenuToggleMethod != null && actionHooks != null)
                        actionHooks.Patch(PauseMenuToggleMethod, prefix: new HarmonyMethod(typeof(CampaignInputBridge).GetMethod(nameof(StockPausePrefix), BindingFlags.Static | BindingFlags.NonPublic)));
                    else Logger.LogWarning("Second-seat pause: PauseMenuManager.GameInput_OnPause missing.");
                }
                var gm = GameplayManager.Instance;
                if (gm == null || this.other == null || PauseMenuToggleMethod == null) return;
                if (SecondaryActor(gm) == null) return;
                // A book the second seat reads is closed by its own Pause (SecondSeatBookInput); stock ignores pause
                // while any book is open anyway.
                if (gm.IsBookActive()) return;
                if (JustClosedBook) return;
                bool pad = SecondaryUsesGamepad();
                bool pressed = false;
                try { pressed = this.other.Player.Pause.WasPressedThisFrame(); } catch { }
                var keyboard = UnityEngine.InputSystem.Keyboard.current;
                if (!pad && keyboard != null && keyboard[UnityEngine.InputSystem.Key.Escape].wasPressedThisFrame) pressed = true;
                if (!pressed) return;
                // Same press already reached the stock menu (shared device) - do not toggle twice.
                if (stockPauseFrame == Time.frameCount) return;
                var pm = Core.Types.Static<PauseMenuManager>.instance;
                if (pm == null) return;
                secondPauseRouting = true;
                try { PauseMenuToggleMethod.Invoke(pm, null); }
                finally { secondPauseRouting = false; }
                Logger.LogInfo("Second seat toggled the pause menu (" + (pad ? "pad" : "keyboard") + ").");
            } catch (Exception ex) { WarnOnce("Second-seat pause failed: " + (ex.InnerException ?? ex).Message); }
        }
    }
}
