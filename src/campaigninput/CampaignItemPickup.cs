using System;
using System.Collections.Generic;
using System.Reflection;
using HarmonyLib;
using Unity.Netcode;
using UnityEngine;

namespace ScratchCreek.LocalCoop {
    // BaseItem implemented stock co-op for one local owner: Interaction() and the multi-grab
    // callback always read InteractionHandler.Instance / FirstPersonController.localPlayer. When
    // Tessa is the picker on the same client, those point at Marcus, so the item would attach to
    // his hand. Swap both statics for the duration of the pickup call chain.
    public sealed partial class CampaignInputBridge {
        // Steam build: InteractionHandler.Instance lives in NetStatic<InteractionHandler>._instance and is lazily
        // resolved with FindFirstObjectByType, so with two local actors it can land on either one.
        static readonly FieldInfo HandlerInstanceField =
            typeof(Core.Types.NetStatic<InteractionHandler>).GetField("_instance", BindingFlags.Static | BindingFlags.NonPublic)
            ?? typeof(InteractionHandler).GetField("<Instance>k__BackingField", BindingFlags.Static | BindingFlags.NonPublic);
        static readonly FieldInfo FpcHandlerField = AccessTools.DeclaredField(typeof(FirstPersonController), "interactionHandler");
        static readonly MethodInfo BaseItemInteractedMethod = AccessTools.DeclaredMethod(typeof(BaseItem), "Interacted", new[] { typeof(InteractionHandler) });
        static readonly MethodInfo BaseItemInteractionMethod = AccessTools.DeclaredMethod(typeof(BaseItem), "Interaction", Type.EmptyTypes);
        static readonly MethodInfo MultiPickedUpMethod = AccessTools.DeclaredMethod(typeof(MultiGrabItem), "OnAnyHolderPickedUp", new[] { typeof(object), typeof(EventArgs) });
        static readonly MethodInfo GrabberThrowMethod = AccessTools.DeclaredMethod(typeof(MultiGrabItemGrabber), "ThrowItem", Type.EmptyTypes);
        static readonly MethodInfo MultiFixedMethod = AccessTools.DeclaredMethod(typeof(MultiGrabItem), "FixedUpdate", Type.EmptyTypes);
        static readonly MethodInfo GrabberDropMethod = AccessTools.DeclaredMethod(typeof(MultiGrabItemGrabber), "HandleGrabberDrop", Type.EmptyTypes);
        static readonly FieldInfo RightGrabberField = AccessTools.DeclaredField(typeof(MultiGrabItem), "rightGrabber");
        static readonly FieldInfo LeftGrabberField = AccessTools.DeclaredField(typeof(MultiGrabItem), "leftGrabber");
        static readonly FieldInfo RightHolderField = AccessTools.DeclaredField(typeof(MultiGrabItem), "rightGripHolder");
        static readonly FieldInfo LeftHolderField = AccessTools.DeclaredField(typeof(MultiGrabItem), "leftGripHolder");
        static readonly FieldInfo RightPositionField = AccessTools.DeclaredField(typeof(MultiGrabItem), "gripRightPosition");
        static readonly FieldInfo LeftPositionField = AccessTools.DeclaredField(typeof(MultiGrabItem), "gripLeftPosition");
        static readonly FieldInfo CarriedField = AccessTools.DeclaredField(typeof(MultiGrabItem), "isCarried");
        static readonly FieldInfo ItemColliderField = AccessTools.DeclaredField(typeof(BaseItem), "collider");
        static readonly FieldInfo ItemParentField = AccessTools.DeclaredField(typeof(BaseItem), "parentTransfrom");
        static readonly FieldInfo ItemCurrentHandlerField = AccessTools.DeclaredField(typeof(BaseItem), "currentIHandler");
        static readonly FieldInfo ItemRbField = AccessTools.DeclaredField(typeof(BaseItem), "rb");
        static readonly MethodInfo RemoveParentClientMethod = AccessTools.DeclaredMethod(typeof(BaseItem), "RemoveParentClientRpc", Type.EmptyTypes);
        static readonly FieldInfo ItemHolderCcField = AccessTools.DeclaredField(typeof(BaseItem), "holderCharacterController");
        static readonly MethodInfo BaseInteractedMethod = AccessTools.Method(typeof(Interactable), "Interacted", new[] { typeof(InteractionHandler) });
        static readonly MethodInfo SetHoldingTextMethod = AccessTools.Method(typeof(BaseItem), "SetIHoldingControlsText", Type.EmptyTypes);
        static readonly Dictionary<BaseItem, InteractionHandler> itemHandlers = new Dictionary<BaseItem, InteractionHandler>();
        static readonly MethodInfo RequestGripMethod = AccessTools.DeclaredMethod(typeof(MultiGrabItem), "RequestGripServerRpc", new[] { typeof(bool), typeof(Vector3), typeof(ServerRpcParams) });
        static readonly MethodInfo AnyHolderThrownMethod = AccessTools.DeclaredMethod(typeof(MultiGrabItem), "OnAnyHolderThrown", new[] { typeof(object), typeof(EventArgs) });
        static readonly MethodInfo ReleaseGripMethod = AccessTools.DeclaredMethod(typeof(MultiGrabItem), "ReleaseGripServerRpc", new[] { typeof(bool), typeof(ServerRpcParams) });
        static readonly Dictionary<MultiGrabItemGrabber, FirstPersonController> grabberActors = new Dictionary<MultiGrabItemGrabber, FirstPersonController>();
        static InteractionHandler pickupHandler;

        void BindItemPickup(Harmony hooks, BindingFlags flags) {
            var controlsSetter = AccessTools.DeclaredMethod(typeof(UIManager), "SetContorlsString", new[] { typeof(UnityEngine.Localization.LocalizedString) });
            if (controlsSetter != null)
                hooks.Patch(controlsSetter, prefix: new HarmonyMethod(typeof(CampaignInputBridge).GetMethod(nameof(SkipGlobalControlsPrefix), flags)));
            // Stock Interactable.Selected saves "the current controls line" to restore it on DeSelected. Run in the
            // second seat's scope it read the FIRST seat's line and later wrote it on the second half (the partner's
            // "take" prompt showed up over the other player's door). In that scope the current line is the seat's own.
            var controlsGetter = AccessTools.DeclaredMethod(typeof(UIManager), "GetControlsText", Type.EmptyTypes);
            if (controlsGetter != null)
                hooks.Patch(controlsGetter, prefix: new HarmonyMethod(typeof(CampaignInputBridge).GetMethod(nameof(SecondaryControlsGetterPrefix), flags)));
            var controlsClear = AccessTools.DeclaredMethod(typeof(UIManager), "ClearContorlsText", Type.EmptyTypes);
            if (controlsClear != null)
                hooks.Patch(controlsClear, prefix: new HarmonyMethod(typeof(CampaignInputBridge).GetMethod(nameof(ClearGlobalControlsPrefix), flags)));
            BindSplitFade(hooks, flags);
            if (BaseItemInteractedMethod != null)
                hooks.Patch(BaseItemInteractedMethod,
                    prefix: new HarmonyMethod(typeof(CampaignInputBridge).GetMethod(nameof(ItemPickupDirect), flags)));
            if (BaseItemInteractedMethod != null)
                hooks.Patch(BaseItemInteractedMethod,
                    prefix: new HarmonyMethod(typeof(CampaignInputBridge).GetMethod(nameof(PickupPrefix), flags)),
                    finalizer: new HarmonyMethod(typeof(CampaignInputBridge).GetMethod(nameof(PickupClear), flags)));
            if (BaseItemInteractionMethod != null)
                hooks.Patch(BaseItemInteractionMethod, prefix: new HarmonyMethod(typeof(CampaignInputBridge).GetMethod(nameof(InteractionAttach), flags)));
            if (MultiPickedUpMethod != null)
                hooks.Patch(MultiPickedUpMethod,
                    prefix: new HarmonyMethod(typeof(CampaignInputBridge).GetMethod(nameof(LocalPlayerPrefix), flags)),
                    finalizer: new HarmonyMethod(typeof(CampaignInputBridge).GetMethod(nameof(LocalPlayerPostfix), flags)));
            if (GrabberThrowMethod != null)
                hooks.Patch(GrabberThrowMethod, prefix: new HarmonyMethod(typeof(CampaignInputBridge).GetMethod(nameof(GrabberThrowPrefix), flags)));
            if (ReleaseGripMethod != null)
                hooks.Patch(ReleaseGripMethod,
                    prefix: new HarmonyMethod(typeof(CampaignInputBridge).GetMethod(nameof(ReleasePrefix), flags)),
                    finalizer: new HarmonyMethod(typeof(CampaignInputBridge).GetMethod(nameof(ReleaseFinalizer), flags)));
            if (MultiFixedMethod != null)
                hooks.Patch(MultiFixedMethod,
                    prefix: new HarmonyMethod(typeof(CampaignInputBridge).GetMethod(nameof(HolderLocalPlayerPrefix), flags)),
                    finalizer: new HarmonyMethod(typeof(CampaignInputBridge).GetMethod(nameof(HolderLocalPlayerFinalizer), flags)));
            if (GrabberDropMethod != null)
                hooks.Patch(GrabberDropMethod,
                    prefix: new HarmonyMethod(typeof(CampaignInputBridge).GetMethod(nameof(GrabberDropPrefix), flags)),
                    finalizer: new HarmonyMethod(typeof(CampaignInputBridge).GetMethod(nameof(HolderLocalPlayerFinalizer), flags)));
            if (RequestGripMethod != null)
                hooks.Patch(RequestGripMethod, prefix: new HarmonyMethod(typeof(CampaignInputBridge).GetMethod(nameof(DoubleLocalGripPrefix), flags)));
            if (AnyHolderThrownMethod != null)
                hooks.Patch(AnyHolderThrownMethod,
                    prefix: new HarmonyMethod(typeof(CampaignInputBridge).GetMethod(nameof(AnyHolderThrownPrefix), flags)),
                    finalizer: new HarmonyMethod(typeof(CampaignInputBridge).GetMethod(nameof(HolderLocalPlayerFinalizer), flags)));
            // Stock RemoveParentClientRpc throws the item along InteractionHandler.Instance's camera, which is
            // always the primary seat. Run it as the seat that actually holds the item.
            if (RemoveParentClientMethod != null)
                hooks.Patch(RemoveParentClientMethod,
                    prefix: new HarmonyMethod(typeof(CampaignInputBridge).GetMethod(nameof(ThrowInstancePrefix), flags)),
                    finalizer: new HarmonyMethod(typeof(CampaignInputBridge).GetMethod(nameof(InstanceScopeFinalizer), flags)));
            if (SetHoldingTextMethod != null)
                hooks.Patch(SetHoldingTextMethod, prefix: new HarmonyMethod(typeof(CampaignInputBridge).GetMethod(nameof(SkipHoldingTextPrefix), flags)));
        }

        // Deterministic local pickup: the stock path defers the attach to a network round trip and
        // resolves the handler from InteractionHandler.Instance, which can only ever be one seat.
        static bool inForcedPickup;
        static bool suppressGlobalControls;

        // The game has one shared "controls" line; while the second seat is picking something up it
        // must not overwrite what the first seat sees on its half of the screen.
        // A controls line written while the second seat's own code runs (sitting down, getting up,
        // scripted prompts) belongs on the second half of the screen, not over the first player's.
        static bool SkipGlobalControlsPrefix(UnityEngine.Localization.LocalizedString __0) {
            if (suppressGlobalControls) return false;
            if (InSecondaryScope && SplitView.Present) { secondaryControls = __0; return false; }
            return true;
        }
        static bool SecondaryControlsGetterPrefix(ref UnityEngine.Localization.LocalizedString __result) {
            if (!(InSecondaryScope && SplitView.Present)) return true;
            __result = secondaryControls == null || secondaryControls.IsEmpty ? new UnityEngine.Localization.LocalizedString() : secondaryControls;
            return false;
        }
        static bool ClearGlobalControlsPrefix() {
            if (InSecondaryScope && SplitView.Present) { secondaryControls = null; return false; }
            return true;
        }

        static bool ItemPickupDirect(BaseItem __instance, InteractionHandler __0) {
            if (!SplitView.Present || __instance == null || __0 == null || inForcedPickup) return true;
            if (__0.IsHolding()) return false;
            ForcePickup(__0, __instance);
            return false;
        }

        // pickupHandler is a transient scope: the previous value rides in per-call state and is put back in a
        // finalizer (a postfix is skipped on exceptions and cleared an outer scope with null).
        struct PickScope { internal bool Set; internal InteractionHandler Previous; }

        static void PickupPrefix(BaseItem __instance, InteractionHandler __0, out PickScope __state) {
            __state = new PickScope { Set = true, Previous = pickupHandler };
            pickupHandler = __0;
            if (__instance == null || __0 == null) return;
            itemHandlers[__instance] = __0;
            if (__instance is MultiGrabItemGrabber grabber && __0.firstPersonController != null)
                grabberActors[grabber] = __0.firstPersonController;
        }

        // InteractionHandler.Instance swap for stock code that has no handler parameter. The previous value
        // rides in Harmony's per-call state, so nested/re-entrant scopes restore exactly what they replaced.
        // instanceScopeDepth/realInstance remember what the singleton was BEFORE the outermost swap, so logic
        // that needs "the native seat's handler" (PrimaryInstance) never depends on which seat a callback
        // is currently running as.
        struct InstanceScope { internal bool Swapped; internal InteractionHandler Saved; }
        static int instanceScopeDepth;
        static InteractionHandler realInstance;
        internal static InteractionHandler PrimaryInstance => instanceScopeDepth > 0 ? realInstance : InteractionHandler.Instance;
        static InstanceScope EnterInstanceScope(InteractionHandler handler) {
            var scope = new InstanceScope { Saved = InteractionHandler.Instance };
            if (handler != null && HandlerInstanceField != null && !ReferenceEquals(handler, scope.Saved)) {
                if (instanceScopeDepth == 0) realInstance = scope.Saved;
                instanceScopeDepth++;
                HandlerInstanceField.SetValue(null, handler);
                scope.Swapped = true;
            }
            return scope;
        }
        static void ExitInstanceScope(InstanceScope scope) {
            if (!scope.Swapped) return;
            try { if (HandlerInstanceField != null) HandlerInstanceField.SetValue(null, scope.Saved); }
            finally {
                if (instanceScopeDepth > 0) instanceScopeDepth--;
                if (instanceScopeDepth == 0) realInstance = null;
            }
        }
        static void ThrowInstancePrefix(BaseItem __instance, out InstanceScope __state) {
            __state = default;
            if (!SplitView.Present || __instance == null || ItemCurrentHandlerField == null) return;
            var holder = ItemCurrentHandlerField.GetValue(__instance) as InteractionHandler;
            if (holder != null) __state = EnterInstanceScope(holder);
        }
        static Exception InstanceScopeFinalizer(InstanceScope __state, Exception __exception) {
            ExitInstanceScope(__state);
            return __exception;
        }

        static void GrabberThrowPrefix(MultiGrabItemGrabber __instance) {
            // Keep the mapping until the release RPC confirms which side was freed.
            if (__instance == null) return;
            FirstPersonController actor;
            grabberActors.TryGetValue(__instance, out actor);
            self?.Logger.LogInfo("Grabber released: " + (__instance.isRight ? "right" : "left") + " by " + (actor != null ? actor.name : "?") + ".");
        }

        // FirstPersonController.localPlayer swap. The previous value travels in Harmony's per-call state
        // (never in a shared static), so nested/re-entrant calls restore exactly what they replaced, and
        // a previous value of null is restored too.
        struct LocalSwap { internal bool Swapped; internal FirstPersonController Saved; }
        static LocalSwap SwapLocalPlayer(FirstPersonController actor) {
            var swap = new LocalSwap { Swapped = true, Saved = FirstPersonController.localPlayer };
            if (actor != null) FirstPersonController.localPlayer = actor;
            return swap;
        }
        static void RestoreLocalPlayer(LocalSwap swap) {
            if (swap.Swapped) FirstPersonController.localPlayer = swap.Saved;
        }

        static FirstPersonController HolderActor(MultiGrabItem item) {
            var right = RightGrabberField == null ? null : RightGrabberField.GetValue(item) as MultiGrabItemGrabber;
            var left = LeftGrabberField == null ? null : LeftGrabberField.GetValue(item) as MultiGrabItemGrabber;
            FirstPersonController actor;
            if (right != null && right.held.Value && grabberActors.TryGetValue(right, out actor)) return actor;
            if (left != null && left.held.Value && grabberActors.TryGetValue(left, out actor)) return actor;
            return null;
        }

        static void HolderLocalPlayerPrefix(MultiGrabItem __instance, out LocalSwap __state) {
            __state = SwapLocalPlayer(HolderActor(__instance));
        }

        static void GrabberDropPrefix(MultiGrabItemGrabber __instance, out LocalSwap __state) {
            FirstPersonController actor = null;
            if (__instance != null) grabberActors.TryGetValue(__instance, out actor);
            __state = SwapLocalPlayer(actor);
        }

        static void HolderLocalPlayerFinalizer(LocalSwap __state) { RestoreLocalPlayer(__state); }

        static FirstPersonController ActorForSide(MultiGrabItem item, bool right) {
            var grabber = (right ? RightGrabberField : LeftGrabberField)?.GetValue(item) as MultiGrabItemGrabber;
            FirstPersonController actor;
            return grabber != null && grabberActors.TryGetValue(grabber, out actor) ? actor : null;
        }

        // Stock refuses a second grip from the same client. Both local actors share one client, so
        // accept the free opposite side and set the duo speed on both actors.
        static bool DoubleLocalGripPrefix(MultiGrabItem __instance, bool gripRight, Vector3 gripPosition, ServerRpcParams rpcParams) {
            if (!SplitView.Present) return true;
            ulong sender = rpcParams.Receive.SenderClientId;
            if (sender != NetworkManager.Singleton.LocalClientId) return true;
            var right = RightHolderField?.GetValue(__instance) as NetworkVariable<ulong>;
            var left = LeftHolderField?.GetValue(__instance) as NetworkVariable<ulong>;
            var carried = CarriedField?.GetValue(__instance) as NetworkVariable<bool>;
            if (right == null || left == null || carried == null) return true;
            NetworkVariable<ulong> side = gripRight ? right : left;
            NetworkVariable<ulong> other = gripRight ? left : right;
            self?.Logger.LogInfo("Grip request right=" + gripRight + " sender=" + sender + " rightHolder=" + right.Value +
                " leftHolder=" + left.Value + " carried=" + carried.Value + ".");
            if (side.Value != ulong.MaxValue) return true;
            if (other.Value != ulong.MaxValue && other.Value != sender) return true;
            // One actor may not hold both grips just because both seats share this client id.
            var mine = ActorForSide(__instance, gripRight);
            if (mine != null && ReferenceEquals(mine, ActorForSide(__instance, !gripRight)) && other.Value != ulong.MaxValue) {
                self?.WarnOnce("Second grip refused: the same actor already holds the other side of " + __instance.name + ".");
                return true;
            }
            side.Value = sender;
            var pos = (gripRight ? RightPositionField : LeftPositionField)?.GetValue(__instance) as NetworkVariable<Vector3>;
            if (pos != null) pos.Value = gripPosition;
            if (!carried.Value) {
                carried.Value = true;
                __instance.NetworkObject.ChangeOwnership(sender);
                ActorForSide(__instance, gripRight)?.SetSpeedFactor(__instance.slowDownFactorSolo);
            } else {
                ActorForSide(__instance, true)?.SetSpeedFactor(__instance.slowDownFactorDuo);
                ActorForSide(__instance, false)?.SetSpeedFactor(__instance.slowDownFactorDuo);
            }
            return false;
        }

        static void AnyHolderThrownPrefix(MultiGrabItem __instance, object sender, out LocalSwap __state) {
            __state = default;
            var grabber = sender as MultiGrabItemGrabber;
            if (grabber == null) return;
            FirstPersonController actor;
            grabberActors.TryGetValue(grabber, out actor);
            __state = SwapLocalPlayer(actor);
            var remaining = grabber.isRight ? ActorForSide(__instance, false) : ActorForSide(__instance, true);
            remaining?.SetSpeedFactor(__instance.slowDownFactorSolo);
        }

        static void ReleasePrefix(MultiGrabItem __instance, bool gripRight, out MultiGrabItemGrabber __state) {
            __state = ((gripRight ? RightGrabberField : LeftGrabberField)?.GetValue(__instance)) as MultiGrabItemGrabber;
        }

        static void ReleaseFinalizer(MultiGrabItemGrabber __state) {
            if (__state == null) return;
            grabberActors.Remove(__state);
            itemHandlers.Remove(__state);
        }

        static Exception PickupClear(PickScope __state, Exception __exception) {
            if (__state.Set) pickupHandler = __state.Previous;
            return __exception;
        }

        // Tessa's holding text goes to her own cloned widget, not the shared UIManager prompt.
        static bool SkipHoldingTextPrefix(BaseItem __instance) {
            var handler = ItemCurrentHandlerField == null ? null : ItemCurrentHandlerField.GetValue(__instance) as InteractionHandler;
            return handler == null || ReferenceEquals(handler, PrimaryInstance);
        }

        internal static void ForcePickup(InteractionHandler handler, BaseItem item) {
            if (handler == null || item == null) return;
            if (inForcedPickup) return;
            if (ItemCurrentHandlerField != null) {
                var holder = ItemCurrentHandlerField.GetValue(item) as InteractionHandler;
                if (holder != null && !ReferenceEquals(holder, handler) && holder.currentItem == item) {
                    self?.WarnOnce("Pickup refused: " + item.name + " is already held by " + holder.name + ".");
                    return;
                }
            }
            if (!item.gameObject.activeInHierarchy) {
                self?.WarnOnce("Pickup refused: " + item.name + " is inactive.");
                return;
            }
            if (handler.currentItem != null) {
                if (!ReferenceEquals(handler.currentItem, item)) self?.WarnOnce("Pickup refused: " + handler.name + " already holds " + handler.currentItem.name + ".");
                return;
            }
            PruneItemMaps();
            var previousPickup = pickupHandler;
            inForcedPickup = true;
            bool secondary = !ReferenceEquals(handler, PrimaryInstance);
            if (secondary) suppressGlobalControls = true;
            try {
                pickupHandler = handler;
                itemHandlers[item] = handler;
                InteractionAttach(item);
                // Campaign beats listen for the stock pickup event. Raising it synchronously inside
                // the attach re-enters the grabber's grip RPC and blows the stack, so wait a frame.
                if (handler != null && handler.isActiveAndEnabled)
                    handler.StartCoroutine(RaisePickedUpNextFrame(item, handler));
            } catch (Exception ex) { self?.WarnOnce("Forced pickup failed: " + ex.Message); }
            finally {
                inForcedPickup = false; if (secondary) suppressGlobalControls = false;
                // Left set, this stale handler became the fallback target of every later attach/swap.
                pickupHandler = previousPickup;
            }
        }

        static readonly FieldInfo PickedUpEventField = AccessTools.Field(typeof(BaseItem), "OnItemPickedUp");

        // The stock pickup raises this event from PickedUpRpc; campaign beats (couch, clothes box,
        // fallen tree) hang their dialogue off it, so the forced pickup has to raise it as well.
        static System.Collections.IEnumerator RaisePickedUpNextFrame(BaseItem item, InteractionHandler handler) {
            yield return null;
            yield return null;
            RaisePickedUp(item, handler);
        }

        static void RaisePickedUp(BaseItem item, InteractionHandler handler) {
            if (item == null || PickedUpEventField == null) return;
            // Two frames have passed: the item may have been dropped, thrown, destroyed or taken by the
            // other seat. A story beat must only hear about a pickup that is still true.
            if (handler == null || handler.currentItem != item) {
                self?.Logger.LogInfo("Deferred pickup event skipped for " + item.name + ": no longer held by that seat.");
                return;
            }
            var handlers = PickedUpEventField.GetValue(item) as EventHandler;
            if (handlers == null) return;
            var saved = FirstPersonController.localPlayer;
            var instance = EnterInstanceScope(handler);
            try {
                if (handler.firstPersonController != null)
                    FirstPersonController.localPlayer = handler.firstPersonController;
                handlers(item, EventArgs.Empty);
            } catch (Exception ex) { self?.WarnOnce("Picked-up event failed: " + ex.Message); }
            finally { FirstPersonController.localPlayer = saved; ExitInstanceScope(instance); }
        }

        // Static maps keyed by Unity objects keep destroyed items alive across scenes; drop dead keys.
        static void PruneItemMaps() {
            if (itemHandlers.Count + grabberActors.Count < 32) return;
            List<BaseItem> deadItems = null;
            foreach (var kv in itemHandlers) if (kv.Key == null) (deadItems ?? (deadItems = new List<BaseItem>())).Add(kv.Key);
            if (deadItems != null) foreach (var k in deadItems) itemHandlers.Remove(k);
            List<MultiGrabItemGrabber> deadGrabbers = null;
            foreach (var kv in grabberActors) if (kv.Key == null || kv.Value == null) (deadGrabbers ?? (deadGrabbers = new List<MultiGrabItemGrabber>())).Add(kv.Key);
            if (deadGrabbers != null) foreach (var k in deadGrabbers) grabberActors.Remove(k);
        }

        static InteractionHandler HandlerFor(BaseItem item) {
            InteractionHandler handler;
            if (item != null && itemHandlers.TryGetValue(item, out handler)) return handler;
            if (item is MultiGrabItemGrabber grabber) {
                FirstPersonController actor;
                if (grabberActors.TryGetValue(grabber, out actor) && actor != null) return actor.GetComponent<InteractionHandler>();
            }
            return pickupHandler;
        }

        // Replacement for BaseItem.Interaction(). Runs after the RPC round trip, so the handler is
        // resolved from the item (delayed) rather than the transient pickup scope.
        static bool InteractionAttach(BaseItem __instance) {
            if (!SplitView.Present) return true;
            if (__instance != null && ItemCurrentHandlerField != null) {
                var existing = ItemCurrentHandlerField.GetValue(__instance) as InteractionHandler;
                if (existing != null && existing.currentItem == __instance) return false;
            }
            var handler = HandlerFor(__instance);
            self?.Logger.LogInfo("Item attach " + (__instance == null ? "<null>" : __instance.name) + " handler=" + (handler == null ? "-" : handler.name) + ".");
            if (handler == null || BaseInteractedMethod == null) return true;
            try {
                BaseInteractedMethod.Invoke(__instance, new object[] { handler });
                if (ItemColliderField != null) handler.itemCollider = ItemColliderField.GetValue(__instance) as Collider;
                handler.currentItem = __instance;
                handler.SetIsHoldingNetworkedServerRpc(true);
                ItemCurrentHandlerField?.SetValue(__instance, handler);
                if (!__instance.speedOverride) __instance.UpdatePlayerSpeedFactor(__instance.slowDownFactor);
                var parent = __instance.twoHanded ? handler.itemHereCentre : handler.itemHereSide;
                ItemParentField?.SetValue(__instance, parent);
                var collider = ItemColliderField == null ? null : ItemColliderField.GetValue(__instance) as Collider;
                if (collider != null) collider.enabled = false;
                // Stock PickedUpRpc makes the body kinematic; without it gravity keeps building velocity while
                // the item is glued to the hand and the later throw impulse stacks on top of it.
                var body = ItemRbField == null ? null : ItemRbField.GetValue(__instance) as Rigidbody;
                if (body != null) body.isKinematic = true;
                __instance.OnObjectDisabled?.Invoke(__instance);
                ItemHolderCcField?.SetValue(__instance, handler.GetComponent<CharacterController>());
                handler.InteractableInteractedServerRpc(__instance.GetNetworkObject());
                SetHoldingTextMethod?.Invoke(__instance, null);
                itemHandlers.Remove(__instance);
                if (Verbose) self?.Logger.LogInfo("Item attached: hold=" + handler.IsHolding() + " inHand=" + __instance.inHand() + ".");
                return false;
            } catch (Exception ex) {
                self?.Logger.LogWarning("Item attach failed: " + ex.Message);
                return true;
            }
        }

        // MultiGrabItem.OnAnyHolderPickedUp reads the picker as Network.GetPlayerData(grabber.OwnerClientId),
        // and both local actors share the native client id. While the secondary actor is the picker that
        // lookup must answer with the secondary record, otherwise the couch / clothes-box beat (which picks
        // its line by e.PickerSurvivor) speaks the wrong character's dialogue. Counted, finalizer-restored.
        static int pickerSecondaryDepth;
        struct PickerScope { internal LocalSwap Local; internal bool Secondary; }

        static void LocalPlayerPrefix(object sender, out PickerScope __state) {
            var grabber = sender as MultiGrabItemGrabber;
            FirstPersonController actor = null;
            if (grabber == null || !grabberActors.TryGetValue(grabber, out actor) || actor == null)
                actor = pickupHandler == null ? null : pickupHandler.firstPersonController;
            __state = new PickerScope { Local = SwapLocalPlayer(actor) };
            if (actor != null && SplitView.Present && IsPlayableSurvivor(secondaryRecord.survivor)
                && ReferenceEquals(actor.transform, SecondaryActor(GameplayManager.Instance))) {
                pickerSecondaryDepth++;
                __state.Secondary = true;
            }
        }

        // Finalizer, not postfix: a throwing OnAnyHolderPickedUp must not leave the swapped actor behind.
        static void LocalPlayerPostfix(PickerScope __state) {
            RestoreLocalPlayer(__state.Local);
            if (__state.Secondary && pickerSecondaryDepth > 0) pickerSecondaryDepth--;
        }
    }
}
