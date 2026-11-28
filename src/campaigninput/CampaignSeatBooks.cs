using System;
using System.Collections.Generic;
using System.Reflection;
using HarmonyLib;
using UnityEngine;

namespace ScratchCreek.LocalCoop {
    // Readable books (guest book, history books). Stock opens them as a full-screen layer and pauses the reader.
    // In split-screen the reader's half shows the book laid out the way the game's own canvas would lay it out on a
    // screen of that half's width (full width, half scale, full height), the other seat keeps playing, and only the
    // reader turns the pages and closes the book.
    public sealed partial class CampaignInputBridge {
        static Interactable openBook;
        static bool bookBySecondary, bookNavRouting, bookCloseRouting, booksLogged;
        static float bookPadPrevX;
        static readonly Dictionary<RectTransform, BookHome> bookHomes = new Dictionary<RectTransform, BookHome>();
        struct BookHome { internal Vector2 AnchorMin, AnchorMax, Pivot, Size, Pos; internal Vector3 Scale; }
        static readonly MethodInfo GuestBookPauseMethod = AccessTools.DeclaredMethod(typeof(GuestBook), "GameInput_OnPause");
        static readonly MethodInfo BookItemPauseMethod = AccessTools.DeclaredMethod(typeof(BookInteractable), "GameInput_OnPause");

        void BindSeatBooks(Harmony hooks, BindingFlags flags) {
            int n = 0;
            void Pre(MethodInfo m, string hook) {
                if (m == null) { gateNotes.Add("books: missing target for " + hook); return; }
                hooks.Patch(m, prefix: new HarmonyMethod(typeof(CampaignInputBridge).GetMethod(hook, flags))); n++;
            }
            void Post(MethodInfo m, string hook) {
                if (m == null) { gateNotes.Add("books: missing target for " + hook); return; }
                hooks.Patch(m, postfix: new HarmonyMethod(typeof(CampaignInputBridge).GetMethod(hook, flags))); n++;
            }
            Pre(AccessTools.DeclaredMethod(typeof(GuestBook), "Interacted", new[] { typeof(InteractionHandler) }), nameof(BookOpenPrefix));
            Pre(AccessTools.DeclaredMethod(typeof(BookInteractable), "Interacted", new[] { typeof(InteractionHandler) }), nameof(BookOpenPrefix));
            Pre(GuestBookPauseMethod, nameof(BookPausePrefix));
            Pre(BookItemPauseMethod, nameof(BookPausePrefix));
            Pre(AccessTools.DeclaredMethod(typeof(BookUI), "GameInput_OnNavigate"), nameof(BookNavigatePrefix));
            Pre(AccessTools.DeclaredMethod(typeof(UIManager), "HideCrosshair", new[] { typeof(bool) }), nameof(HideCrosshairPrefix));
            Post(AccessTools.DeclaredMethod(typeof(GameplayManagerParsonage), "SetActiveBook"), nameof(BooksPostfix));
            Post(AccessTools.DeclaredMethod(typeof(GameplayManagerParsonageDark), "SetActiveBook"), nameof(BooksPostfix));
            Logger.LogInfo("Seat books ready (" + n + " hooks).");
        }

        static bool BookIsOpen() {
            var gm = GameplayManager.Instance;
            return openBook != null && gm != null && gm.IsBookActive();
        }

        static bool BookOpenPrefix(Interactable __instance) {
            var gm = GameplayManager.Instance;
            if (gm == null || gm.IsBookActive()) return true;
            openBook = __instance;
            bookBySecondary = InSecondaryScope && SplitView.Present;
            bookPadPrevX = 0f;
            self?.Logger.LogInfo("Book " + __instance.name + " opened by the " + (bookBySecondary ? "second seat (" + secondaryRecord.survivor + ")" : "first seat") + ".");
            return true;
        }

        // The first seat's pause key must not close a book the second seat is reading (and vice versa: the second
        // seat closes its book through SecondSeatBookInput, inside its own scope).
        // When the Pause press that closes a book was seen (both seats). The same press, or its trailing repeat a few
        // frames later, must not open the pause menu right after the book closes.
        internal static float bookClosedAt = -10f;
        internal static bool JustClosedBook => SplitView.Present && Time.unscaledTime - bookClosedAt < 0.35f;

        static bool BookPausePrefix(Interactable __instance) {
            if (SplitView.Present && BookIsOpen()) bookClosedAt = Time.unscaledTime;
            if (!SplitView.Present || !bookBySecondary || bookCloseRouting) return true;
            if (!ReferenceEquals(__instance, openBook)) return true;
            return InSecondaryScope;
        }

        static bool BookNavigatePrefix() {
            if (!SplitView.Present || !bookBySecondary || bookNavRouting) return true;
            return !BookIsOpen();
        }

        // The stock crosshair is the first seat's; the second seat has its own copy (hidden while it reads).
        internal static bool secondCrosshairHidden;
        static bool HideCrosshairPrefix(bool hide) {
            if (!(InSecondaryScope && SplitView.Present)) return true;
            secondCrosshairHidden = hide;
            return false;
        }

        // The actor reading a book right now (or null). Its pause is the book's, not a cutscene.
        internal static FirstPersonController BookReader(FirstPersonController first, FirstPersonController second) {
            if (!BookIsOpen() || first == null || second == null) return null;
            var sec = SecondaryActor(GameplayManager.Instance);
            var secFpc = sec == null ? null : sec.GetComponent<FirstPersonController>();
            if (secFpc == null) return null;
            if (bookBySecondary) return secFpc;
            return ReferenceEquals(first, secFpc) ? second : first;
        }

        // Runs inside the second seat's scope. Returns true while that seat is reading (its other keys stay quiet so
        // typing in the guest book does not throw, talk or lock doors).
        bool SecondSeatBookInput(UnityEngine.InputSystem.Keyboard keyboard) {
            if (!SplitView.Present || !bookBySecondary || !BookIsOpen()) return false;
            bool pad = SecondaryUsesGamepad();
            bool close = this.other != null && this.other.Player.Pause.WasPressedThisFrame();
            if (!pad && keyboard != null && keyboard[UnityEngine.InputSystem.Key.Escape].wasPressedThisFrame) close = true;
            if (close) {
                var m = openBook is GuestBook ? GuestBookPauseMethod : BookItemPauseMethod;
                bookCloseRouting = true;
                try { m?.Invoke(openBook, null); self?.Logger.LogInfo("Second seat closed book " + openBook.name + "."); }
                catch (Exception ex) { self?.WarnOnce("Second-seat book close failed: " + (ex.InnerException ?? ex).Message); }
                finally { bookCloseRouting = false; }
                return true;
            }
            int dir = 0;
            if (pad) {
                float x = 0f;
                try { if (this.other != null) x = this.other.Player.Move.ReadValue<Vector2>().x; } catch { }
                if (x > 0.5f && bookPadPrevX <= 0.5f) dir = 1;
                else if (x < -0.5f && bookPadPrevX >= -0.5f) dir = -1;
                bookPadPrevX = x;
            } else if (keyboard != null) {
                if (keyboard[UnityEngine.InputSystem.Key.RightArrow].wasPressedThisFrame) dir = 1;
                else if (keyboard[UnityEngine.InputSystem.Key.LeftArrow].wasPressedThisFrame) dir = -1;
            }
            if (dir != 0) {
                BookUI ui = null;
                foreach (var b in UnityEngine.Object.FindObjectsByType<BookUI>(FindObjectsSortMode.None)) if (b != null && b.isActiveAndEnabled) { ui = b; break; }
                if (ui != null) {
                    bookNavRouting = true;
                    try { if (dir > 0) ui.NextPage(); else ui.PreviousPage(); }
                    finally { bookNavRouting = false; }
                }
            }
            return true;
        }

        static void BooksPostfix(MonoBehaviour __instance, bool value) {
            if (!value || __instance == null) return;
            try {
                var type = __instance.GetType();
                var books = AccessTools.Field(type, "booksGameObject")?.GetValue(__instance) as GameObject;
                var arrows = AccessTools.Field(type, "booksArrows")?.GetValue(__instance) as GameObject;
                bool split = SplitView.Present;
                int side = InSecondaryScope ? 1 : 0;
                if (!booksLogged && books != null) { booksLogged = true; LogBookLayer(books); if (arrows != null) LogBookLayer(arrows); }
                int placed = 0;
                if (PlaceLayer(books, side, split)) placed++;
                if (arrows != null && (books == null || !arrows.transform.IsChildOf(books.transform)) && PlaceLayer(arrows, side, split)) placed++;
                if (split) self?.Logger.LogInfo("Book layer placed on the " + (side == 1 ? "second" : "first") + " seat half (" + placed + " layer(s)).");
            } catch (Exception ex) { self?.WarnOnce("Book placement failed: " + ex.Message); }
        }

        // The book layers are full-screen containers (stretched over their canvas) with the book and the arrows
        // anchored to the centre. Reshaping the container itself into "a screen as wide as the window and twice as
        // tall, at half scale" lays its content out exactly as on a screen of one half's size. No reparenting:
        // the layers hold scene objects that NGO refuses to move before they are spawned.
        static bool PlaceLayer(GameObject go, int side, bool split) {
            var rt = go == null ? null : go.transform as RectTransform;
            var host = rt == null ? null : rt.parent as RectTransform;
            if (rt == null || host == null) return false;
            var canvas = go.GetComponent<Canvas>();
            if (canvas != null && canvas.isRootCanvas) { self?.WarnOnce("Book layer " + go.name + " is a root canvas; left full-screen."); return false; }
            if (!bookHomes.TryGetValue(rt, out var home))
                bookHomes[rt] = home = new BookHome { AnchorMin = rt.anchorMin, AnchorMax = rt.anchorMax, Pivot = rt.pivot, Size = rt.sizeDelta, Pos = rt.anchoredPosition, Scale = rt.localScale };
            rt.anchorMin = home.AnchorMin; rt.anchorMax = home.AnchorMax; rt.pivot = home.Pivot;
            rt.sizeDelta = home.Size; rt.anchoredPosition = home.Pos; rt.localScale = home.Scale;
            if (!split) return true;
            var r = host.rect;
            const float s = 0.5f;
            rt.anchorMin = rt.anchorMax = new Vector2(0.5f, 0.5f);
            rt.pivot = new Vector2(0.5f, 0.5f);
            rt.sizeDelta = new Vector2(r.width, r.height / s);
            rt.localScale = new Vector3(home.Scale.x * s, home.Scale.y * s, home.Scale.z);
            rt.anchoredPosition = new Vector2((side == 1 ? 0.25f : -0.25f) * r.width, 0f);
            return true;
        }

        static void LogBookLayer(GameObject go) {
            try {
                var rt = go.transform as RectTransform;
                var canvas = go.GetComponentInParent<Canvas>(true);
                var root = canvas == null ? null : canvas.rootCanvas;
                var sb = new System.Text.StringBuilder("Book layer " + Path(go.transform));
                if (rt != null) sb.Append(" anchors=" + rt.anchorMin + ".." + rt.anchorMax + " size=" + rt.rect.size + " scale=" + rt.localScale);
                if (root != null) sb.Append(" canvas=" + root.name + " mode=" + root.renderMode + " cam=" + (root.worldCamera == null ? "-" : root.worldCamera.name + " rect=" + root.worldCamera.rect) + " sf=" + root.scaleFactor.ToString("0.00"));
                sb.Append(" root=" + (go.GetComponent<Canvas>() != null && go.GetComponent<Canvas>().isRootCanvas));
                foreach (Transform c in go.transform) {
                    var crt = c as RectTransform;
                    sb.Append(" | " + c.name + (crt == null ? "" : " " + crt.anchorMin + ".." + crt.anchorMax + " " + crt.rect.size));
                }
                self?.Logger.LogInfo(sb.ToString());
            } catch (Exception ex) { self?.WarnOnce("Book layer log failed: " + ex.Message); }
        }
    }
}
