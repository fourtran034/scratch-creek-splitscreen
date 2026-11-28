using System;
using System.Collections.Generic;
using System.Reflection;
using HarmonyLib;
using UnityEngine;

namespace ScratchCreek.LocalCoop {
    // The game has one phone UI (PhoneManager) that always belongs to "the local player". In local split-screen the
    // second seat needs it too: chapters wait for Tessa to text (Suburb: dad, Parsonage: towels) or Marcus to answer.
    // Stage 1: the same stock phone, opened and closed by whichever seat pressed its own Phone key, run inside that
    // seat's identity scope (contacts, InteractionHandler.TogglePhone, OnRead callbacks), placed over that seat's half.
    // While one seat uses it, the other seat's Phone key does nothing (no stealing).
    // Story methods that only act when the *local* survivor is X (e.g. TessaDadTextTrigger.TessaTextDad) are re-run
    // inside the second seat's scope when X is the second seat's survivor.
    public sealed partial class CampaignInputBridge {
        static readonly FieldInfo PhoneIsOpenField = AccessTools.Field(typeof(PhoneManager), "isPhoneOpen");
        static readonly FieldInfo PhoneScreenField = AccessTools.Field(typeof(PhoneManager), "phoneScreen");
        static readonly FieldInfo PhonePanelField = AccessTools.Field(typeof(PhoneManager), "phonePanel");
        static RectTransform phonePanelRect; static Vector2 phonePanelMin, phonePanelMax; static bool phonePanelLogged;
        static bool phoneBySecondary, phoneCloseRouting;
        static float phoneHomeX = float.NaN;
        static RectTransform phoneHomeRect;
        static readonly Dictionary<MethodBase, Survivor> asSurvivorMethods = new Dictionary<MethodBase, Survivor>();
        static bool asSurvivorRunning;

        void BindSecondPhone(Harmony hooks, BindingFlags flags) {
            var toggle = AccessTools.DeclaredMethod(typeof(PhoneManager), "TogglePhonePanel", Type.EmptyTypes);
            var open = AccessTools.DeclaredMethod(typeof(PhoneManager), "OpenPhonePanel", Type.EmptyTypes);
            var close = AccessTools.DeclaredMethod(typeof(PhoneManager), "ClosePhonePanel", Type.EmptyTypes);
            if (toggle == null || open == null || close == null || PhoneIsOpenField == null || PhoneScreenField == null) { gateNotes.Add("second phone: PhoneManager members missing"); return; }
            hooks.Patch(toggle, prefix: new HarmonyMethod(typeof(CampaignInputBridge).GetMethod(nameof(PhoneTogglePrefix), flags)));
            hooks.Patch(open, postfix: new HarmonyMethod(typeof(CampaignInputBridge).GetMethod(nameof(PhoneOpenPostfix), flags)));
            hooks.Patch(close, prefix: new HarmonyMethod(typeof(CampaignInputBridge).GetMethod(nameof(PhoneClosePrefix), flags)));
            hooks.Patch(toggle, postfix: new HarmonyMethod(typeof(CampaignInputBridge).GetMethod(nameof(PhoneTogglePostfix), flags)));
            var setTab = AccessTools.DeclaredMethod(typeof(PhoneManager), "SetTabToMsg", new[] { typeof(MSGData) });
            if (setTab != null && PhoneTabMsgField != null)
                hooks.Patch(setTab, prefix: new HarmonyMethod(typeof(CampaignInputBridge).GetMethod(nameof(PhoneSetTabPrefix), flags)));
            else gateNotes.Add("second phone: SetTabToMsg/tabMSGData missing");
            var showMsg = AccessTools.DeclaredMethod(typeof(PhoneNotification), "ShowMSG", new[] { typeof(MSGData) });
            var showNav = AccessTools.DeclaredMethod(typeof(PhoneNotification), "ShowNavgo", new[] { typeof(MSGData) });
            if (showMsg != null && NotifOnField != null && NotifOffField != null)
                hooks.Patch(showMsg, prefix: new HarmonyMethod(typeof(CampaignInputBridge).GetMethod(nameof(NotifShowMsgPrefix), flags)));
            else gateNotes.Add("second phone: PhoneNotification.ShowMSG missing");
            if (showNav != null && NotifOnField != null && NotifOffField != null)
                hooks.Patch(showNav, prefix: new HarmonyMethod(typeof(CampaignInputBridge).GetMethod(nameof(NotifShowNavPrefix), flags)));
            // Stock NeedRender asks "is the local player driving?" - the native seat, also inside the passenger's scope,
            // so the routed banner was placed on the passenger's half and then never drawn.
            var needRender = AccessTools.DeclaredMethod(typeof(PhoneNotification), "NeedRender");
            if (needRender != null)
                hooks.Patch(needRender, prefix: new HarmonyMethod(typeof(CampaignInputBridge).GetMethod(nameof(NotifNeedRenderPrefix), flags)));
            else gateNotes.Add("second phone: PhoneNotification.NeedRender missing");
            AsSurvivor(hooks, flags, typeof(TessaDadTextTrigger), "TessaTextDad", Survivor.Tessa);
            // Phone-key listeners for one survivor's story: stock runs them on that survivor's own machine only.
            OnlySurvivor(hooks, flags, typeof(GameplayManagerParsonage), "Instance_OnTessaPhone", Survivor.Tessa);
            OnlySurvivor(hooks, flags, typeof(GameplayManagerParsonage), "Instance_OnMarcusPhone", Survivor.Marcus);
            // Called from Tessa's phone but meant for Marcus's machine (prepares his call to the front desk).
            AsSurvivor(hooks, flags, typeof(Bathtub), "PrepareForTowelCallRpc", Survivor.Marcus, fromEitherSeat: true);
            BindSeatWidgets(hooks, flags);
            BindSeatBooks(hooks, flags);
            // Chapter 4 (ScratchCreek) and 5 (Parsonage): texts, prompts and story steps called from timers or dialogue
            // (outside any seat) that only act for "the local" Marcus or Tessa.
            AsSurvivor(hooks, flags, typeof(GameplayManagerScratchCreek), "GetMarcusDadText", Survivor.Marcus);
            AsSurvivor(hooks, flags, typeof(GameplayManagerScratchCreek), "GetMarcusDadKeepMeInTheLoopText", Survivor.Marcus);
            AsSurvivor(hooks, flags, typeof(GameplayManagerScratchCreek), "GetTessaEllieText", Survivor.Tessa);
            AsSurvivor(hooks, flags, typeof(GameplayManagerScratchCreek), "GetTessaDadTextMauryCalledMe", Survivor.Tessa);
            AsSurvivor(hooks, flags, typeof(GameplayManagerScratchCreek), "GetTessaDadTextDontLeaveMeHanging", Survivor.Tessa);
            AsSurvivor(hooks, flags, typeof(GameplayManagerParsonage), "GetMarcusMoveMaxText", Survivor.Marcus);
            AsSurvivor(hooks, flags, typeof(GameplayManagerParsonage), "GetMarcusDadText1", Survivor.Marcus);
            AsSurvivor(hooks, flags, typeof(GameplayManagerParsonage), "GetTessaDadText1", Survivor.Tessa);
            AsSurvivor(hooks, flags, typeof(GameplayManagerParsonage), "ReadyToTextTessa", Survivor.Marcus);
            AsSurvivor(hooks, flags, typeof(GameplayManagerParsonage), "ReadyToTextMarcus", Survivor.Tessa);
            AsSurvivor(hooks, flags, typeof(GameplayManagerParsonage), "BobbyHenryTalkDone", Survivor.Marcus);
            AsSurvivor(hooks, flags, typeof(GameplayManagerParsonage), "HangTowelsInBathroom", Survivor.Marcus);
            AsSurvivor(hooks, flags, typeof(GameplayManagerParsonage), "GroundFloorPottyHandler_OnPeed", Survivor.Marcus);
            // Mixed bodies (shared steps + "if local is X" steps), idempotent: run as usual, then once more as the
            // second seat when it is X, so X's own steps happen too.
            AsSurvivor(hooks, flags, typeof(GameplayManagerParsonage), "TessaCanLeaveToSign", Survivor.Tessa, alsoNative: true);
            AsSurvivor(hooks, flags, typeof(GameplayManagerParsonage), "PrepareChurchForMarcus", Survivor.Marcus, alsoNative: true);
        }

        // ---- whose phone a message belongs to ----
        static readonly FieldInfo PhoneTabMsgField = AccessTools.Field(typeof(PhoneManager), "tabMSGData");
        static readonly FieldInfo NotifOnField = AccessTools.Field(typeof(PhoneNotification), "onScreenPosition");
        static readonly FieldInfo NotifOffField = AccessTools.Field(typeof(PhoneNotification), "offScreenPosition");
        static bool tabRouting, notifRouting;
        static MSGData stashedTab; static PhoneManager stashedTabOwner;
        static PhoneNotification notifHome; static Vector3 notifOnHome, notifOffHome; static int notifSideLogged = -9;

        // Chats in Marcus's phone: his dad, work, Tessa, the movers. Chats in Tessa's phone: her dad, Marcus, Ellie.
        internal static Survivor PhoneOwnerOf(MSGData m) {
            if (m == null) return Survivor.None;
            switch (m.notificationPerson) {
                case ToPerson.TessaDad: case ToPerson.Marcus: case ToPerson.Ellie: return Survivor.Tessa;
                case ToPerson.NavGo: return Survivor.None;
                default: return Survivor.Marcus;
            }
        }

        static bool OwnedBySecondSeat(MSGData m) {
            var owner = PhoneOwnerOf(m);
            return owner != Survivor.None && owner == secondaryRecord.survivor;
        }

        // The pending "open the phone to text X" belongs to X's owner: its prompt goes to that seat's half and
        // drivers/sitting checks are made for that seat.
        static bool PhoneSetTabPrefix(PhoneManager __instance, MSGData mSGData) {
            if (tabRouting || InSecondaryScope || !SplitView.Active || mSGData == null || !OwnedBySecondSeat(mSGData)) return true;
            tabRouting = true;
            EnterSecondaryScope();
            try { __instance.SetTabToMsg(mSGData); }
            finally { ExitSecondaryScope(); tabRouting = false; }
            return false;
        }

        // A seat opening its own phone must not consume the other seat's pending chat.
        static void StashForeignTab(PhoneManager pm) {
            stashedTab = null; stashedTabOwner = null;
            if (PhoneTabMsgField == null || pm == null) return;
            var tab = PhoneTabMsgField.GetValue(pm) as MSGData;
            var owner = PhoneOwnerOf(tab);
            if (tab == null || owner == Survivor.None) return;
            Survivor me = Survivor.None;
            try { me = PlayerData.GetLocal().survivor; } catch { return; }
            if (me == owner) return;
            stashedTab = tab; stashedTabOwner = pm;
            PhoneTabMsgField.SetValue(pm, null);
            self?.Logger.LogInfo("Phone opened by the other seat: pending chat " + tab.notificationPerson + " kept for " + owner + ".");
        }

        static void PhoneTogglePostfix(PhoneManager __instance) {
            if (stashedTab == null || !ReferenceEquals(stashedTabOwner, __instance)) return;
            try { if (PhoneTabMsgField.GetValue(__instance) == null) PhoneTabMsgField.SetValue(__instance, stashedTab); }
            catch { }
            stashedTab = null; stashedTabOwner = null;
        }

        // ---- phone notification banner on the receiver's half ----
        static void PlaceNotification(PhoneNotification n, int side) {
            try {
                var on = NotifOnField.GetValue(n) as Transform; var off = NotifOffField.GetValue(n) as Transform;
                if (on == null || off == null) return;
                if (!ReferenceEquals(notifHome, n)) { notifHome = n; notifOnHome = on.position; notifOffHome = off.position; }
                float dx = 0f;
                if (side != 0) {
                    var canvas = n.GetComponentInParent<Canvas>();
                    var root = canvas != null ? canvas.rootCanvas.transform as RectTransform : null;
                    float width = root != null ? root.rect.width * root.lossyScale.x : Screen.width;
                    dx = side * width * 0.25f;
                }
                on.position = new Vector3(notifOnHome.x + dx, notifOnHome.y, notifOnHome.z);
                off.position = new Vector3(notifOffHome.x + dx, notifOffHome.y, notifOffHome.z);
                if (notifSideLogged != side) { notifSideLogged = side; self?.Logger.LogInfo("Phone notification placed on " + (side > 0 ? "second seat half" : side < 0 ? "first seat half" : "full screen") + " (dx=" + dx.ToString("0") + ")."); }
            } catch (Exception ex) { self?.WarnOnce("Phone notification placement failed: " + ex.Message); }
        }

        static void NotifShowMsgPrefix(PhoneNotification __instance, MSGData notificationData) {
            if (!SplitView.Active) { if (notifHome != null) PlaceNotification(__instance, 0); return; }
            bool second = InSecondaryScope || OwnedBySecondSeat(notificationData);
            if (!InSecondaryScope && PhoneOwnerOf(notificationData) == Survivor.None) second = false;
            PlaceNotification(__instance, second ? 1 : -1);
        }

        // NavGo banners are for whoever is not driving. The stock check looks at the native seat only, so a
        // passenger in the second seat never saw them; run the banner in the passenger's scope instead.
        static bool NotifNeedRenderPrefix(ref bool __result) {
            if (!notifRouting) return true;
            __result = true;
            return false;
        }

        static bool NotifShowNavPrefix(PhoneNotification __instance, MSGData notificationData) {
            if (!SplitView.Active) { if (notifHome != null) PlaceNotification(__instance, 0); return true; }
            if (notifRouting || InSecondaryScope) { PlaceNotification(__instance, InSecondaryScope ? 1 : -1); return true; }
            bool nativeDriving = false;
            try { nativeDriving = Core.Types.NetStatic<GameplayManager>.Instance.GetIsLocalPlayerDriving(); } catch { }
            if (!nativeDriving) { PlaceNotification(__instance, -1); return true; }
            notifRouting = true;
            EnterSecondaryScope();
            try { __instance.ShowNavgo(notificationData); }
            finally { ExitSecondaryScope(); notifRouting = false; }
            return false;
        }

        static readonly HashSet<MethodBase> anySeatSurvivorMethods = new HashSet<MethodBase>();
        static readonly Dictionary<MethodBase, Survivor> onlySurvivorMethods = new Dictionary<MethodBase, Survivor>();

        // The survivor whose code is running right now (second seat inside its scope, otherwise the native seat).
        static Survivor ScopeSurvivor() => InSecondaryScope ? secondaryRecord.survivor : OppositeSurvivor(secondaryRecord.survivor);

        void OnlySurvivor(Harmony hooks, BindingFlags flags, Type type, string method, Survivor survivor) {
            var m = AccessTools.DeclaredMethod(type, method);
            if (m == null) { gateNotes.Add("only-survivor: " + type.Name + "." + method + " missing"); return; }
            onlySurvivorMethods[m] = survivor;
            hooks.Patch(m, prefix: new HarmonyMethod(typeof(CampaignInputBridge).GetMethod(nameof(OnlySurvivorPrefix), flags)));
        }

        static bool OnlySurvivorPrefix(MethodBase __originalMethod) {
            if (!SplitView.Present || !IsPlayableSurvivor(secondaryRecord.survivor)) return true;
            return !onlySurvivorMethods.TryGetValue(__originalMethod, out var who) || ScopeSurvivor() == who;
        }

        void AsSurvivor(Harmony hooks, BindingFlags flags, Type type, string method, Survivor survivor, bool alsoNative = false, bool fromEitherSeat = false) {
            var m = AccessTools.DeclaredMethod(type, method);
            if (m == null) { gateNotes.Add("as-survivor: " + type.Name + "." + method + " missing"); return; }
            asSurvivorMethods[m] = survivor;
            if (fromEitherSeat) anySeatSurvivorMethods.Add(m);
            if (alsoNative) hooks.Patch(m, postfix: new HarmonyMethod(typeof(CampaignInputBridge).GetMethod(nameof(AlsoAsSurvivorPostfix), flags)));
            else hooks.Patch(m, prefix: new HarmonyMethod(typeof(CampaignInputBridge).GetMethod(nameof(AsSurvivorPrefix), flags)));
        }

        static void AlsoAsSurvivorPostfix(object __instance, MethodBase __originalMethod, object[] __args) {
            if (asSurvivorRunning || InSecondaryScope || !SplitView.Present) return;
            if (!asSurvivorMethods.TryGetValue(__originalMethod, out var who) || secondaryRecord.survivor != who) return;
            asSurvivorRunning = true;
            EnterSecondaryScope();
            try {
                self?.Logger.LogInfo("Second seat also runs " + __originalMethod.DeclaringType.Name + "." + __originalMethod.Name + " as " + who + ".");
                __originalMethod.Invoke(__instance, __args);
            } catch (TargetInvocationException ex) { self?.WarnOnce("As-survivor call failed: " + (ex.InnerException ?? ex).Message); }
            finally { ExitSecondaryScope(); asSurvivorRunning = false; }
        }

        // Runs the original once more inside the second seat's scope when the method is meant for that seat's survivor.
        static bool AsSurvivorPrefix(object __instance, MethodBase __originalMethod, object[] __args) {
            if (!asSurvivorRunning && InSecondaryScope && SplitView.Present && anySeatSurvivorMethods.Contains(__originalMethod)
                && asSurvivorMethods.TryGetValue(__originalMethod, out var native) && secondaryRecord.survivor != native) {
                // Reached from the second seat but meant for the native seat's survivor: run it outside the scope.
                int depth = 0;
                asSurvivorRunning = true;
                while (InSecondaryScope) { ExitSecondaryScope(); depth++; }
                try {
                    self?.Logger.LogInfo("Native seat runs " + __originalMethod.DeclaringType.Name + "." + __originalMethod.Name + " as " + native + ".");
                    __originalMethod.Invoke(__instance, __args);
                } catch (TargetInvocationException ex) { self?.WarnOnce("As-survivor call failed: " + (ex.InnerException ?? ex).Message); }
                finally { for (int i = 0; i < depth; i++) EnterSecondaryScope(); asSurvivorRunning = false; }
                return false;
            }
            if (asSurvivorRunning || InSecondaryScope || !SplitView.Present) return true;
            if (!asSurvivorMethods.TryGetValue(__originalMethod, out var who) || secondaryRecord.survivor != who) return true;
            asSurvivorRunning = true;
            EnterSecondaryScope();
            try {
                self?.Logger.LogInfo("Second seat runs " + __originalMethod.DeclaringType.Name + "." + __originalMethod.Name + " as " + who + ".");
                __originalMethod.Invoke(__instance, __args);
                if (__instance is TessaDadTextTrigger) MoveWidgetToSecondHalf(TessaDadUiField?.GetValue(__instance) as GameObject);
            } catch (TargetInvocationException ex) { self?.WarnOnce("As-survivor call failed: " + (ex.InnerException ?? ex).Message); }
            finally { ExitSecondaryScope(); asSurvivorRunning = false; }
            return false;
        }

        static readonly FieldInfo TessaDadUiField = AccessTools.Field(typeof(TessaDadTextTrigger), "tessaTextDadUI");
        static readonly HashSet<int> movedSeatWidgets = new HashSet<int>();
        static readonly FieldInfo MenuControlsTextField = AccessTools.Field(typeof(GameInputControlsText), "menuControlsText");

        // Stock widgets drawn for "the local player" (e.g. Tessa's "text dad" hint at the bottom left) belong to the
        // second seat's half when that seat's survivor is the one they are for. Shift once by half a screen.
        static void MoveWidgetToSecondHalf(GameObject go) {
            try {
                var rt = go == null ? null : go.transform as RectTransform;
                if (rt == null || !SplitView.Active || !movedSeatWidgets.Add(rt.GetInstanceID())) return;
                var canvas = rt.GetComponentInParent<Canvas>();
                float delta = canvas == null || canvas.scaleFactor <= 0.01f ? Screen.width * 0.5f : Screen.width * 0.5f / canvas.scaleFactor;
                var before = rt.anchoredPosition;
                rt.anchoredPosition = new Vector2(before.x + delta, before.y);
                // Its key glyph follows the global (first seat's) scheme; paint it once for the second seat's device and
                // stop it from repainting on the first seat's scheme changes.
                bool pad = self != null && self.SecondaryUsesGamepad();
                foreach (var c in go.GetComponentsInChildren<GameInputControlsText>(true)) {
                    var ls = MenuControlsTextField?.GetValue(c) as UnityEngine.Localization.LocalizedString;
                    var tmp = c.GetComponent<TMPro.TMP_Text>();
                    if (ls != null && tmp != null && !ls.IsEmpty) { var text = Localize(ls, pad); if (!string.IsNullOrEmpty(text)) tmp.text = text; }
                    c.enabled = false;
                }
                self?.Logger.LogInfo("Seat widget " + go.name + " moved to the second seat half: " + before + " -> " + rt.anchoredPosition + (pad ? " (pad glyphs)." : " (keyboard glyphs)."));
            } catch (Exception ex) { self?.WarnOnce("Seat widget move failed: " + ex.Message); }
        }

        static bool PhoneIsOpen(PhoneManager pm) {
            try { return pm != null && (bool)PhoneIsOpenField.GetValue(pm); } catch { return false; }
        }

        // One phone, one user at a time; the seat that opened it is the only one that can close it with its key.
        static bool PhoneTogglePrefix(PhoneManager __instance) {
            if (!SplitView.Active) { phoneBySecondary = false; return true; }
            bool open = PhoneIsOpen(__instance);
            if (open && phoneBySecondary != InSecondaryScope) return false;
            if (!open) { phoneBySecondary = InSecondaryScope; StashForeignTab(__instance); }
            return true;
        }

        // Code outside any seat (dialogue, scripted closes) closes the phone for whoever holds it.
        static bool PhoneClosePrefix(PhoneManager __instance) {
            if (phoneCloseRouting || !SplitView.Active || !phoneBySecondary || InSecondaryScope) return true;
            phoneCloseRouting = true;
            EnterSecondaryScope();
            try { __instance.ClosePhonePanel(); }
            finally { ExitSecondaryScope(); phoneCloseRouting = false; }
            return false;
        }

        // The stock phone panel is a full-screen layer (dim background + phone at the bottom right). In split-screen it is
        // confined to the half of the seat that opened it: the phone sits at that half's bottom right and only that half dims.
        static void PhoneOpenPostfix(PhoneManager __instance) {
            try {
                var go = PhonePanelField == null ? null : PhonePanelField.GetValue(__instance) as GameObject;
                var rt = go == null ? null : go.transform as RectTransform;
                if (rt == null) return;
                if (!ReferenceEquals(phonePanelRect, rt)) { phonePanelRect = rt; phonePanelMin = rt.anchorMin; phonePanelMax = rt.anchorMax; phonePanelLogged = false; }
                if (!phonePanelLogged) { phonePanelLogged = true; self?.Logger.LogInfo("Phone panel stock anchors " + phonePanelMin + ".." + phonePanelMax + " offsets " + rt.offsetMin + "/" + rt.offsetMax + "."); }
                if (!SplitView.Active) { rt.anchorMin = phonePanelMin; rt.anchorMax = phonePanelMax; return; }
                float x0 = InSecondaryScope ? 0.5f : 0f, x1 = InSecondaryScope ? 1f : 0.5f;
                float w = phonePanelMax.x - phonePanelMin.x;
                rt.anchorMin = new Vector2(x0 + phonePanelMin.x * (x1 - x0), phonePanelMin.y);
                rt.anchorMax = new Vector2(x0 + (phonePanelMin.x + w) * (x1 - x0), phonePanelMax.y);
                self?.Logger.LogInfo("Phone opened by " + (InSecondaryScope ? "second seat (" + secondaryRecord.survivor + ")" : "first seat") + " on its half " + x0 + ".." + x1 + ".");
            } catch (Exception ex) { self?.WarnOnce("Phone placement failed: " + ex.Message); }
        }

        // Called inside the second seat's scope from ManageSecondSeat.
        static void SecondSeatPhonePressed() {
            var pm = Core.Types.Static<PhoneManager>.instance;
            if (pm == null) return;
            if (PhoneIsOpen(pm) && !phoneBySecondary) { self?.Logger.LogInfo("Second seat phone key ignored: the first seat is using the phone."); return; }
            // Same as the stock Phone key: every listener (the phone itself and story steps waiting for this seat to
            // pick up its phone, e.g. texting for towels) runs, inside this seat's scope.
            try { GameInput.Phone.Invoke(); }
            catch (Exception ex) { self?.WarnOnce("Second seat phone action failed: " + ex.Message); }
        }
    }
}
