using System;
using System.Collections;
using System.Collections.Generic;
using System.Reflection;
using HarmonyLib;
using UnityEngine;

namespace ScratchCreek.LocalCoop {
    // Stock chapters send the same RPC to both machines and branch on "is the local player Marcus": each client
    // plays its own survivor's half of a scene (one of them talks to someone while the other overhears something,
    // one of them hears knocks at a door, ...). Locally there is one client, the native seat's, so the second
    // survivor's halves never ran and the chapter waited forever.
    //  (1) Seat-owned RPC bodies run inside the second seat's scope when that seat plays the survivor they are for.
    //  (2) "Press Talk to start" conversations (ConverseOnInput) arm for whichever seat is the stock starter.
    //  (3) One dialogue system serves both seats: a conversation one seat starts while the other seat's
    //      conversation runs waits for it to finish, instead of being dropped or cutting the running one.
    public sealed partial class CampaignInputBridge {
        static bool converseRouting;
        // True while the armed "press Talk" conversation is the second seat's to start (stock: only that machine arms it).
        internal static bool talkStarterSecond;
        static readonly FieldInfo CanPressTalkField = AccessTools.Field(typeof(GameplayManager), "canPressTalk");
        static readonly MethodInfo TalkPressedMethod = AccessTools.Method(typeof(GameplayManager), "TalkPressed");

        struct PendingConvo {
            internal NPCBase Npc; internal int Node; internal bool IsMarcus, Look, Force, Secondary; internal float Since;
        }
        static readonly List<PendingConvo> pendingConvos = new List<PendingConvo>();
        static int activeConvoSeat = -1;
        static bool convoReplaying, convoPumpRunning, skipStopOnce;
        static PropertyInfo dmActiveProp;
        static bool dmLookedUp;

        void BindSeatStory(Harmony hooks, BindingFlags flags) {
            // Chapter 5: the second seat's own halves of shared scenes.
            AsSurvivor(hooks, flags, typeof(GuestNPC), "StartGuestConversationRpc", Survivor.Tessa);
            AsSurvivor(hooks, flags, typeof(JuliaNPC), "LeaveAfterJumpscareConversation", Survivor.Tessa);
            AsSurvivor(hooks, flags, typeof(JuliaNPC), "TeleportJuliaToJumpscarePosRpc", Survivor.Tessa);
            AsSurvivor(hooks, flags, typeof(HenryNPC), "HenryReachOutsideRoomForRealKnocksRpc", Survivor.Tessa);
            AsSurvivor(hooks, flags, typeof(HenryNPC), "HenryReachedOutsideRoomForFakeKnocksRpc", Survivor.Tessa);
            AsSurvivor(hooks, flags, typeof(HenryNPC), "PeepholeCamera_OnVerticalUpLimitReached", Survivor.Tessa);
            AsSurvivor(hooks, flags, typeof(Bathtub), "ChurchLitRpc", Survivor.Tessa);

            // Coroutines whose every step is one survivor's (hints and the "press Talk" that follows them).
            ScopedIterator(hooks, flags, typeof(JuliaNPC), "SubAfterRoomGiven", Survivor.Tessa);
            ScopedIterator(hooks, flags, typeof(JuliaNPC), "SubAfterJuliaLeavesToGetRoom", Survivor.Tessa);

            BindDreamSplit(hooks, flags);
            BindSeatPeephole(hooks, flags);
            BindConvoFlags(hooks, flags);
            BindNpcSeat(hooks, flags);
            BindColliderFor(hooks, flags);
            BindTunnelSeats(hooks, flags);
            BindEpilogueSeats(hooks, flags);

            var converse = AccessTools.DeclaredMethod(typeof(GameplayManager), "ConverseOnInputRpc");
            if (converse != null) hooks.Patch(converse, prefix: new HarmonyMethod(typeof(CampaignInputBridge).GetMethod(nameof(ConverseOnInputPrefix), flags)));
            else gateNotes.Add("seat story: GameplayManager.ConverseOnInputRpc missing");

            var talkPressed = AccessTools.DeclaredMethod(typeof(GameplayManager), "TalkPressed");
            if (talkPressed != null) hooks.Patch(talkPressed, prefix: new HarmonyMethod(typeof(CampaignInputBridge).GetMethod(nameof(TalkPressedPrefix), flags)));
            var talkUi = AccessTools.DeclaredMethod(typeof(UIManager), "SetTalkTextEnable", new[] { typeof(bool) });
            if (talkUi != null) hooks.Patch(talkUi, prefix: new HarmonyMethod(typeof(CampaignInputBridge).GetMethod(nameof(SetTalkTextPrefix), flags)));
            else gateNotes.Add("seat story: UIManager.SetTalkTextEnable missing");

            var startNode = AccessTools.DeclaredMethod(typeof(NPCBase), "StartConvoFromNode");
            if (startNode != null) hooks.Patch(startNode,
                prefix: new HarmonyMethod(typeof(CampaignInputBridge).GetMethod(nameof(StartConvoFromNodePrefix), flags)),
                postfix: new HarmonyMethod(typeof(CampaignInputBridge).GetMethod(nameof(StartConvoFromNodePostfix), flags)));
            else gateNotes.Add("seat story: NPCBase.StartConvoFromNode missing");

            var stopBH = AccessTools.DeclaredMethod(typeof(GameplayManagerParsonage), "StopBobbyHenryConversation");
            if (stopBH != null) hooks.Patch(stopBH, prefix: new HarmonyMethod(typeof(CampaignInputBridge).GetMethod(nameof(StopBobbyHenryPrefix), flags)));
            var dmType = AccessTools.TypeByName("PixelCrushers.DialogueSystem.DialogueManager");
            var stop = dmType == null ? null : AccessTools.Method(dmType, "StopConversation", Type.EmptyTypes);
            if (stop != null) hooks.Patch(stop, prefix: new HarmonyMethod(typeof(CampaignInputBridge).GetMethod(nameof(DialogueStopPrefix), flags)));
            else gateNotes.Add("seat story: DialogueManager.StopConversation missing");
        }

        static bool ConversationActive() {
            if (!dmLookedUp) {
                dmLookedUp = true;
                var t = AccessTools.TypeByName("PixelCrushers.DialogueSystem.DialogueManager");
                dmActiveProp = t == null ? null : (AccessTools.Property(t, "isConversationActive") ?? AccessTools.Property(t, "IsConversationActive"));
                if (dmActiveProp == null) self?.WarnOnce("Seat story: DialogueManager.isConversationActive not found.");
            }
            try { return dmActiveProp != null && (bool)dmActiveProp.GetValue(null, null); } catch { return false; }
        }

        // ConverseOnInputRpc arms "press Talk when you are close" only on the machine whose survivor starts the talk.
        static readonly FieldInfo ConverseInputArmedField = AccessTools.Field(typeof(GameplayManager), "converseInputWhenPlayersAreClose");
        static readonly FieldInfo ProxiConversationNameField = AccessTools.Field(typeof(GameplayManager), "proxiConversationName");
        static readonly FieldInfo ProxiNodeIdField = AccessTools.Field(typeof(GameplayManager), "proxiNodeID");

        static bool ConverseOnInputPrefix(GameplayManager __instance, MethodBase __originalMethod, object[] __args, bool isMarcusConversationStarter) {
            if (converseRouting || !SplitView.Present) return true;
            var starter = isMarcusConversationStarter ? Survivor.Marcus : Survivor.Tessa;
            if (InSecondaryScope) {
                // Raised from inside the second seat's scope (e.g. the second survivor walked into a story trigger first).
                if (starter == secondaryRecord.survivor) { talkStarterSecond = true; return true; }
                // The native seat starts this talk, but in the second seat's scope the stock "is the local player the
                // starter" check fails and nothing would arm: arm it for the native seat directly.
                talkStarterSecond = false;
                if (ConverseInputArmedField == null || ProxiConversationNameField == null || ProxiNodeIdField == null) {
                    self?.WarnOnce("Talk-to-start: GameplayManager talk fields missing.");
                    return true;
                }
                try {
                    ProxiConversationNameField.SetValue(__instance, __args[0].ToString());
                    ProxiNodeIdField.SetValue(__instance, (int)__args[1]);
                    ConverseInputArmedField.SetValue(__instance, true);
                    self?.Logger.LogInfo("Talk-to-start conversation " + __args[0] + "/" + __args[1] + " armed for the first seat (" + starter + ") from the second seat's scope.");
                } catch (Exception ex) { self?.WarnOnce("Talk-to-start arming failed: " + ex.Message); return true; }
                return false;
            }
            if (starter != secondaryRecord.survivor) { talkStarterSecond = false; return true; }
            talkStarterSecond = true;
            converseRouting = true;
            EnterSecondaryScope();
            try {
                self?.Logger.LogInfo("Talk-to-start conversation armed for the second seat (" + starter + ").");
                __originalMethod.Invoke(__instance, __args);
            } catch (TargetInvocationException ex) { self?.WarnOnce("Talk-to-start routing failed: " + (ex.InnerException ?? ex).Message); }
            finally { ExitSecondaryScope(); converseRouting = false; }
            return false;
        }

        // __state: seat (0 native, 1 second) of a conversation this call really starts, -1 when it starts none.
        static bool StartConvoFromNodePrefix(NPCBase __instance, int nodeId, bool isMarcus, bool makePlayerLookAtNPC, bool forceClosePreviousConversation, out int __state) {
            int seat = InSecondaryScope ? 1 : 0;
            __state = seat;
            if (!SplitView.Present || convoReplaying) return true;
            if (!ConversationActive()) { activeConvoSeat = -1; return true; }
            if (activeConvoSeat < 0 || activeConvoSeat == seat) {
                if (!forceClosePreviousConversation) __state = -1;
                return true;
            }
            pendingConvos.Add(new PendingConvo { Npc = __instance, Node = nodeId, IsMarcus = isMarcus, Look = makePlayerLookAtNPC, Force = forceClosePreviousConversation, Secondary = seat == 1, Since = Time.time });
            self?.Logger.LogInfo("Conversation node " + nodeId + " (" + (seat == 1 ? "second" : "first") + " seat) waits for the other seat's conversation to finish.");
            __state = -1;
            EnsureConvoPump();
            return false;
        }

        static void StartConvoFromNodePostfix(int __state) {
            if (__state >= 0 && SplitView.Present && ConversationActive()) activeConvoSeat = __state;
        }

        static void EnsureConvoPump() {
            if (convoPumpRunning || self == null) return;
            convoPumpRunning = true;
            self.StartCoroutine(ConvoPump());
        }

        static IEnumerator ConvoPump() {
            while (pendingConvos.Count > 0) {
                yield return new WaitForSeconds(0.25f);
                if (!SplitView.Present) { pendingConvos.Clear(); break; }
                if (ConversationActive()) continue;
                activeConvoSeat = -1;
                yield return new WaitForSeconds(0.6f);
                if (ConversationActive() || pendingConvos.Count == 0) continue;
                var p = pendingConvos[0];
                pendingConvos.RemoveAt(0);
                if (p.Npc == null) continue;
                convoReplaying = true;
                if (p.Secondary) EnterSecondaryScope();
                try {
                    p.Npc.StartConvoFromNode(p.Node, p.IsMarcus, p.Look, p.Force);
                    activeConvoSeat = ConversationActive() ? (p.Secondary ? 1 : 0) : -1;
                    self?.Logger.LogInfo("Waiting conversation node " + p.Node + " started for the " + (p.Secondary ? "second" : "first") + " seat after " + (Time.time - p.Since).ToString("0.0") + " s.");
                } catch (Exception ex) { self?.WarnOnce("Waiting conversation failed: " + ex.Message); }
                finally { if (p.Secondary) ExitSecondaryScope(); convoReplaying = false; }
            }
            convoPumpRunning = false;
        }

        // Marcus opened the door on the two men before their (waiting) talk began: drop that talk and keep the
        // other seat's running conversation, instead of the stock StopConversation cutting it.
        static void StopBobbyHenryPrefix() {
            for (int i = pendingConvos.Count - 1; i >= 0; i--) {
                if (pendingConvos[i].Npc is BobbyNPC) {
                    pendingConvos.RemoveAt(i);
                    skipStopOnce = true;
                    self?.Logger.LogInfo("Overheard talk interrupted before it began; the other seat's conversation keeps running.");
                }
            }
        }

        static bool DialogueStopPrefix() {
            if (!skipStopOnce) return true;
            skipStopOnce = false;
            return false;
        }

        // The armed talk belongs to one seat: only that seat's Talk key starts it (stock: only its machine is armed).
        static bool TalkPressedPrefix() {
            if (!SplitView.Present || !talkStarterSecond) return true;
            return InSecondaryScope;
        }

        // Second seat pressed its Talk key (keyboard F): start the armed conversation when it is that seat's to start.
        internal static bool TrySecondSeatTalkToStart() {
            try {
                var gm = GameplayManager.Instance;
                if (!talkStarterSecond || gm == null || CanPressTalkField == null || TalkPressedMethod == null) return false;
                if (!(bool)CanPressTalkField.GetValue(gm)) return false;
                TalkPressedMethod.Invoke(gm, null);
                talkStarterSecond = false;
                self?.Logger.LogInfo("Second seat started the armed conversation with its Talk key.");
                return true;
            } catch (Exception ex) { self?.WarnOnce("Second-seat talk-to-start failed: " + ex.Message); return false; }
        }

        // "Start conversation" prompt: on the half (and with the glyph) of the seat that may start it.
        static bool SetTalkTextPrefix(UIManager __instance, bool value) {
            var me = self;
            if (me == null || !SplitView.Active || !talkStarterSecond) { if (me != null && me.talkRoot != null) me.talkRoot.SetActive(false); return true; }
            me.EnsurePromptHud();
            var stock = TalkTextField == null ? null : TalkTextField.GetValue(__instance) as GameObject;
            if (stock != null && stock.activeSelf) stock.SetActive(false);
            if (me.talkRoot == null) return true;
            if (value && !me.talkRoot.activeSelf) {
                bool pad = me.SecondaryUsesGamepad();
                foreach (var c in me.talkRoot.GetComponentsInChildren<GameInputControlsText>(true)) {
                    var ls = MenuControlsTextField?.GetValue(c) as UnityEngine.Localization.LocalizedString;
                    var tmp = c.GetComponent<TMPro.TMP_Text>();
                    if (ls != null && tmp != null && !ls.IsEmpty) { var text = Localize(ls, pad); if (!string.IsNullOrEmpty(text)) tmp.text = text; }
                    c.enabled = false;
                }
            }
            me.talkRoot.SetActive(value);
            return false;
        }

        static readonly Dictionary<Type, Survivor> scopedIterators = new Dictionary<Type, Survivor>();

        void ScopedIterator(Harmony hooks, BindingFlags flags, Type owner, string method, Survivor who) {
            Type sm = null;
            foreach (var t in owner.GetNestedTypes(BindingFlags.NonPublic | BindingFlags.Public))
                if (t.Name.StartsWith("<" + method + ">", StringComparison.Ordinal)) { sm = t; break; }
            var moveNext = sm == null ? null : AccessTools.DeclaredMethod(sm, "MoveNext");
            if (moveNext == null) { gateNotes.Add("seat story: " + owner.Name + "." + method + " iterator missing"); return; }
            scopedIterators[sm] = who;
            hooks.Patch(moveNext,
                prefix: new HarmonyMethod(typeof(CampaignInputBridge).GetMethod(nameof(ScopedIteratorPrefix), flags)),
                finalizer: new HarmonyMethod(typeof(CampaignInputBridge).GetMethod(nameof(ScopedIteratorFinalizer), flags)));
        }

        static void ScopedIteratorPrefix(object __instance, out bool __state) {
            __state = false;
            if (!SplitView.Present || InSecondaryScope || __instance == null) return;
            if (!scopedIterators.TryGetValue(__instance.GetType(), out var who) || secondaryRecord.survivor != who) return;
            EnterSecondaryScope();
            __state = true;
        }

        static Exception ScopedIteratorFinalizer(bool __state, Exception __exception) {
            if (__state) ExitSecondaryScope();
            return __exception;
        }
    }
}
