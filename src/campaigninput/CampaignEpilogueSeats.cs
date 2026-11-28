using System;
using System.Reflection;
using HarmonyLib;
using UnityEngine;
using UnityEngine.InputSystem;
using UnityEngine.InputSystem.Controls;

namespace ScratchCreek.LocalCoop {
    // The ending text of the last chapter is per survivor: stock shows Marcus's text on Marcus's machine and Tessa's
    // on Tessa's. Locally there is one machine, so only the native seat's survivor got theirs. In split-screen both
    // texts are shown, each on its survivor's half; each seat turns its own pages with its own device, and the
    // shared "ready" is sent only once both seats have read to the end (the one who finishes first keeps the last
    // page up and waits).
    public sealed partial class CampaignInputBridge {
        static readonly FieldInfo EpiMarcusField = AccessTools.Field(typeof(GameplayManagerBillsHouse), "marcusEpilogue");
        static readonly FieldInfo EpiTessaField = AccessTools.Field(typeof(GameplayManagerBillsHouse), "tessaEpilogue");
        static readonly FieldInfo PhTextsField = AccessTools.Field(typeof(PrologueHandler), "introTexts");
        static readonly FieldInfo PhIndexField = AccessTools.Field(typeof(PrologueHandler), "currentTextIndex");
        static readonly FieldInfo PhReadyField = AccessTools.Field(typeof(PrologueHandler), "localPlayerSetReady");
        static readonly FieldInfo PhAudioField = AccessTools.Field(typeof(PrologueHandler), "audioSource");
        static readonly FieldInfo PhPopField = AccessTools.Field(typeof(PrologueHandler), "pop");
        static readonly MethodInfo PhAnyInput = AccessTools.Method(typeof(PrologueHandler), "OnAnyInput");

        // [0] = Marcus's handler, [1] = Tessa's.
        static readonly PrologueHandler[] epiPair = new PrologueHandler[2];
        static readonly bool[] epiDone = new bool[2];
        static readonly PrologueHandler[] epiLastPair = new PrologueHandler[2];
        static readonly System.Collections.Generic.HashSet<int> epiFinished = new System.Collections.Generic.HashSet<int>();
        static bool epiStarting, epiHiding;
        // Set once the two-seat survivor picker has finished; chapter intros run before the actors spawn,
        // so the split itself is not up yet when they start.
        internal static bool TwoSeatSession;
        static bool EpiTwoSeats() {
            if (SplitView.Present) return true;
            return TwoSeatSession && self != null && self.BridgeEnabled && IsLocalOnly(Unity.Netcode.NetworkManager.Singleton);
        }
        static readonly FieldInfo SuburbMaleField = AccessTools.Field(typeof(GameplayManagerSuburb), "maleStartCanvas");
        static readonly FieldInfo SuburbFemaleField = AccessTools.Field(typeof(GameplayManagerSuburb), "femaleStartCanvas");
        static readonly FieldInfo CreekDriverField = AccessTools.Field(typeof(GameplayManagerScratchCreek), "driverStartCanvas");
        static readonly FieldInfo CreekPassengerField = AccessTools.Field(typeof(GameplayManagerScratchCreek), "passengerStartCanvas");
        static PrologueHandler EpiHandlerIn(object owner, FieldInfo f) {
            var v = owner == null || f == null ? null : f.GetValue(owner);
            if (v is PrologueHandler ph) return ph;
            if (v is GameObject go) return go.GetComponentInChildren<PrologueHandler>(true);
            return null;
        }
        // The per-survivor pair a handler belongs to: [0] Marcus's text, [1] Tessa's.
        static bool EpiFindPair(PrologueHandler inst, out PrologueHandler m, out PrologueHandler t) {
            m = t = null;
            var bh = UnityEngine.Object.FindObjectOfType<GameplayManagerBillsHouse>();
            if (bh != null) { m = EpiHandlerIn(bh, EpiMarcusField); t = EpiHandlerIn(bh, EpiTessaField); }
            if (m == null || t == null) {
                var sb = UnityEngine.Object.FindObjectOfType<GameplayManagerSuburb>();
                if (sb != null) { m = EpiHandlerIn(sb, SuburbMaleField); t = EpiHandlerIn(sb, SuburbFemaleField); }
            }
            if (m == null || t == null) {
                // Marcus drives in this chapter.
                var sc = UnityEngine.Object.FindObjectOfType<GameplayManagerScratchCreek>();
                if (sc != null) { m = EpiHandlerIn(sc, CreekDriverField); t = EpiHandlerIn(sc, CreekPassengerField); }
            }
            return m != null && t != null && !ReferenceEquals(m, t) && (ReferenceEquals(inst, m) || ReferenceEquals(inst, t));
        }
        static void EpiActivate(Component c) {
            // The other survivor's text may sit under its own inactive canvas root.
            var chain = new System.Collections.Generic.List<GameObject>();
            for (var tr = c.transform; tr != null && !tr.gameObject.activeInHierarchy; tr = tr.parent) chain.Add(tr.gameObject);
            for (int i = chain.Count - 1; i >= 0; i--) if (!chain[i].activeSelf) chain[i].SetActive(true);
        }

        void BindEpilogueSeats(Harmony hooks, BindingFlags flags) {
            var start = AccessTools.DeclaredMethod(typeof(PrologueHandler), "PrologueStartTimer");
            var update = AccessTools.DeclaredMethod(typeof(PrologueHandler), "Update");
            if (start == null || update == null || PhAnyInput == null || EpiMarcusField == null || EpiTessaField == null || PhIndexField == null || PhTextsField == null || PhReadyField == null) {
                gateNotes.Add("epilogue seats: PrologueHandler/GameplayManagerBillsHouse members missing");
                return;
            }
            hooks.Patch(start, postfix: new HarmonyMethod(typeof(CampaignInputBridge).GetMethod(nameof(EpiStartPostfix), flags)));
            hooks.Patch(update, prefix: new HarmonyMethod(typeof(CampaignInputBridge).GetMethod(nameof(EpiUpdatePrefix), flags)));
            hooks.Patch(PhAnyInput, prefix: new HarmonyMethod(typeof(CampaignInputBridge).GetMethod(nameof(EpiAnyInputPrefix), flags)));
            var timeStart = AccessTools.DeclaredMethod(typeof(TimeIntroHandler), "StartTimeIntro");
            if (timeStart != null) hooks.Patch(timeStart, postfix: new HarmonyMethod(typeof(CampaignInputBridge).GetMethod(nameof(TimeIntroStartPostfix), flags)));
            var hide = AccessTools.DeclaredMethod(typeof(PrologueHandler), "Hide");
            if (hide != null) hooks.Patch(hide, postfix: new HarmonyMethod(typeof(CampaignInputBridge).GetMethod(nameof(EpiHidePostfix), flags)));
        }

        // A survivor-only time card (one survivor wakes up while the other already plays) covers only that
        // survivor's half instead of blacking out the whole window.
        static readonly FieldInfo DarkMarcusTimeField = AccessTools.Field(typeof(GameplayManagerParsonageDark), "marcusTimeIntro");
        static void TimeIntroStartPostfix(TimeIntroHandler __instance) {
            try {
                if (!SplitView.Present || __instance == null) return;
                var dark = UnityEngine.Object.FindObjectOfType<GameplayManagerParsonageDark>();
                if (dark == null || DarkMarcusTimeField == null || !ReferenceEquals(DarkMarcusTimeField.GetValue(dark), __instance)) return;
                var gm = GameplayManager.Instance;
                var cam = gm == null || gm.marcusTransfrom == null ? null : gm.marcusTransfrom.GetComponentInChildren<Camera>(true);
                int half = cam != null && cam.rect.x >= 0.25f ? 1 : 0;
                EpiLayout(__instance, half);
                self?.Logger.LogInfo("Time card: Marcus's wake-up card kept to his half (" + half + "); the other half keeps playing.");
            } catch (Exception ex) { self?.WarnOnce("Time card layout failed: " + ex.Message); }
        }

        // When the game closes the native seat's intro, the other survivor's goes with it.
        static void EpiHidePostfix(PrologueHandler __instance) {
            if (epiHiding) return;
            int i = ReferenceEquals(__instance, epiLastPair[0]) ? 0 : ReferenceEquals(__instance, epiLastPair[1]) ? 1 : -1;
            if (i < 0) return;
            var other = epiLastPair[1 - i];
            epiLastPair[0] = epiLastPair[1] = null;
            if (other == null) return;
            epiHiding = true;
            try { AccessTools.Method(typeof(PrologueHandler), "Hide")?.Invoke(other, null); if (other.gameObject.activeSelf) other.gameObject.SetActive(false); }
            catch (Exception ex) { self?.WarnOnce("Epilogue seats hide failed: " + ex.Message); }
            finally { epiHiding = false; }
        }

        static int EpiSeatOf(PrologueHandler h) => h == null ? -1 : ReferenceEquals(h, epiPair[0]) ? 0 : ReferenceEquals(h, epiPair[1]) ? 1 : -1;

        static void EpiStartPostfix(PrologueHandler __instance) {
            if (epiStarting) return;
            EpiSetup(__instance);
        }

        static void EpiSetup(PrologueHandler __instance) {
            try {
                if (__instance == null || epiFinished.Contains(__instance.GetInstanceID()) || EpiSeatOf(__instance) >= 0) return;
                if (!EpiTwoSeats()) return;
                if (!EpiFindPair(__instance, out var m, out var t)) return;
                epiPair[0] = m; epiPair[1] = t;
                epiDone[0] = epiDone[1] = false;
                var devs = new System.Text.StringBuilder();
                foreach (var d in InputSystem.devices) devs.Append(d.name).Append(d.enabled ? "" : "(off)").Append("=").Append(EpiSurvivorOf(d) == 0 ? "M " : "T ");
                self?.Logger.LogInfo("Epilogue seats: '" + __instance.name + "' started; split " + (SplitView.Present ? "up" : "not up yet") + "; devices " + devs);
                var other = ReferenceEquals(__instance, m) ? t : m;
                if (!other.gameObject.activeInHierarchy) {
                    EpiActivate(other);
                    epiStarting = true;
                    try { other.PrologueStartTimer(); } finally { epiStarting = false; }
                }
                EpiLayout(m, 0);
                EpiLayout(t, 1);
                self?.Logger.LogInfo("Epilogue seats: both survivors' texts shown, Marcus left / Tessa right; ready once both have read.");
            } catch (Exception ex) { self?.WarnOnce("Epilogue seats failed: " + ex.Message); }
        }

        // Puts a full-screen ending into one half of its canvas; content wider than the half is scaled to fit.
        static void EpiLayout(Component h, int half) {
            var rt = h.transform as RectTransform;
            if (rt == null) return;
            var parent = rt.parent as RectTransform;
            float parentW = parent != null ? parent.rect.width : Screen.width;
            float parentH = parent != null ? parent.rect.height : Screen.height;
            float w = rt.rect.width, hgt = rt.rect.height;
            rt.anchorMin = new Vector2(half == 0 ? 0f : 0.5f, 0f);
            rt.anchorMax = new Vector2(half == 0 ? 0.5f : 1f, 1f);
            rt.pivot = new Vector2(0.5f, 0.5f);
            rt.anchoredPosition = Vector2.zero;
            // Keep the original layout box (children are laid out against it) and scale it into the half.
            rt.sizeDelta = new Vector2(w - parentW * 0.5f, hgt - parentH);
            float k = w > 0f ? Mathf.Min(1f, Mathf.Max(parentW * 0.5f / w, 0.6f)) : 1f;
            rt.localScale = new Vector3(k, k, 1f);
            // The black backdrop covers exactly its half, so it never hides the other half's text.
            var black = rt.Find("Black") as RectTransform;
            if (black != null && k > 0f) {
                black.anchorMin = Vector2.zero; black.anchorMax = Vector2.one; black.anchoredPosition = Vector2.zero;
                black.sizeDelta = new Vector2(parentW * 0.5f / k - w, parentH / k - hgt);
            }
            self?.Logger.LogInfo("Epilogue seats: '" + h.name + "' box " + w.ToString("0") + "x" + hgt.ToString("0") + " of " + parentW.ToString("0") + "x" + parentH.ToString("0") + " -> half " + half + " scale " + k.ToString("0.##") + ".");
        }

        // A seat pressed something this frame on one of its own devices. Edge-detected on the held state once per
        // frame (the input system may update outside Update, so wasPressedThisFrame is not reliable here).
        static readonly System.Collections.Generic.Dictionary<int, bool> epiHeld = new System.Collections.Generic.Dictionary<int, bool>();
        static readonly bool[] epiPressedSeat = new bool[2];
        static int epiFrame = -1;
        static bool EpiSeatPressed(int survivor) {
            if (epiFrame != Time.frameCount) {
                epiFrame = Time.frameCount;
                epiPressedSeat[0] = epiPressedSeat[1] = false;
                var bridgeSelf = self;
                foreach (var d in InputSystem.devices) {
                    if (d == null || !d.added || !(d is Keyboard || d is Mouse || d is Gamepad)) continue;
                    bool held = false;
                    if (d is Keyboard kb) held = kb.anyKey.isPressed;
                    else if (d is Mouse ms) held = ms.leftButton.isPressed || ms.rightButton.isPressed;
                    else if (d is Gamepad gp) held = gp.buttonSouth.isPressed || gp.buttonEast.isPressed || gp.buttonWest.isPressed
                            || gp.buttonNorth.isPressed || gp.startButton.isPressed || gp.rightTrigger.isPressed
                            || gp.leftTrigger.isPressed || gp.rightShoulder.isPressed || gp.leftShoulder.isPressed;
                    epiHeld.TryGetValue(d.deviceId, out var was);
                    epiHeld[d.deviceId] = held;
                    if (!held || was) continue;
                    int who = EpiSurvivorOf(d);
                    epiPressedSeat[who] = true;
                    self?.Logger.LogInfo("Epilogue seats: press on " + d.name + " -> " + (who == 0 ? "Marcus" : "Tessa") + ".");
                }
            }
            return epiPressedSeat[survivor];
        }

        // 0 = Marcus, 1 = Tessa. Uses the live seat filter when it is up; before the actors spawn (chapter
        // intros) the pad belongs to the survivor chosen for it and keyboard/mouse to the other one.
        static int EpiSurvivorOf(InputDevice d) {
            var b = self;
            if (b == null) return 0;
            if (b.SeatFilterReady) {
                var gm = GameplayManager.Instance;
                int nativeIdx = gm == null || gm.IsLocalPlayerMarcus() ? 0 : 1;
                return b.NativeSeatOwns(d) ? nativeIdx : 1 - nativeIdx;
            }
            bool padMarcus = b.PadSeat == null || b.PadSeat.Value == CampaignSeat.Marcus;
            return (d is Gamepad) == padMarcus ? 0 : 1;
        }

        static bool EpiUpdatePrefix(PrologueHandler __instance) {
            int seat = EpiSeatOf(__instance);
            if (seat < 0) return true;
            try {
                if (!EpiSeatPressed(seat)) return false;
                PhAnyInput.Invoke(__instance, null);
                var a = PhAudioField?.GetValue(__instance) as AudioSource;
                var pop = PhPopField?.GetValue(__instance) as AudioClip;
                if (a != null && pop != null) { a.pitch = UnityEngine.Random.Range(0.5f, 0.6f); a.PlayOneShot(pop); }
            } catch (Exception ex) { self?.WarnOnce("Epilogue seats input failed: " + ex.Message); return true; }
            return false;
        }

        // The last page of one seat: wait for the other seat before the shared ready goes out.
        static bool EpiAnyInputPrefix(PrologueHandler __instance) {
            int seat = EpiSeatOf(__instance);
            if (seat < 0) return true;
            try {
                if ((bool)PhReadyField.GetValue(__instance)) return false;
                var texts = PhTextsField.GetValue(__instance) as GameObject[];
                int idx = (int)PhIndexField.GetValue(__instance);
                if (texts == null || idx < texts.Length) return true;
                epiDone[seat] = true;
                if (!epiDone[1 - seat]) {
                    PhReadyField.SetValue(__instance, true);
                    self?.Logger.LogInfo("Epilogue seats: " + (seat == 0 ? "Marcus" : "Tessa") + " has read to the end, waiting for the other seat.");
                    return false;
                }
                self?.Logger.LogInfo("Epilogue seats: both seats have read to the end - ready.");
                PhReadyField.SetValue(epiPair[1 - seat], false);
                epiLastPair[0] = epiPair[0]; epiLastPair[1] = epiPair[1];
                if (epiPair[0] != null) epiFinished.Add(epiPair[0].GetInstanceID());
                if (epiPair[1] != null) epiFinished.Add(epiPair[1].GetInstanceID());
                epiPair[0] = epiPair[1] = null;
                return true;
            } catch (Exception ex) { self?.WarnOnce("Epilogue seats ready failed: " + ex.Message); return true; }
        }
    }
}
