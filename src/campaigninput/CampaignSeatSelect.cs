using System;
using System.Reflection;
using HarmonyLib;
using Unity.Netcode;
using UnityEngine;
using UnityEngine.SceneManagement;

namespace ScratchCreek.LocalCoop {
    // The campaign's selection screen is written for one client: it stores a single survivor and asks
    // the connection for a second player. The mod already answers "two players" for gameplay, so the
    // same lie turns this screen into a real two-seat picker: the pad seat picks first, the mouse seat
    // picks the other survivor, and both characters light up with their own names.
    public sealed partial class CampaignInputBridge {
        static readonly MethodInfo ToggleSurvivorMethod =
            AccessTools.DeclaredMethod(typeof(SurvivorSelectUI), "ToggleSurvivor", new[] { typeof(Survivor) });
        static readonly MethodInfo SelectionVisualUpdateMethod =
            AccessTools.DeclaredMethod(typeof(SelectionSurvivorVisual), "UpdateVisual", Type.EmptyTypes);

        internal static bool SelectionSeats;
        bool selPadLocked, selSecondPicked, selReadySent;
        Survivor selPadPick, selMousePick;
        float selStickAt, selReadyAt, selNoticeUntil;
        string selNotice;

        void BindSeatSelect(Harmony hooks, BindingFlags flags) {
            if (ToggleSurvivorMethod == null) { Logger.LogWarning("Seat select: SurvivorSelectUI.ToggleSurvivor missing."); return; }
            hooks.Patch(ToggleSurvivorMethod, prefix: new HarmonyMethod(typeof(CampaignInputBridge).GetMethod(nameof(SeatPickPrefix), flags)));
            Logger.LogInfo("Seat select ready: pad seat picks with the stick and A, mouse seat clicks its survivor.");
        }

        int selReadyRetries;
        static string SurvivorName(Survivor survivor) =>
            survivor == Survivor.Tessa ? ModText("Тесса", "Tessa") :
            survivor == Survivor.Marcus ? ModText("Маркус", "Marcus") : ModText("никто", "Nobody");

        static string LocalPlayerOneName() => ModText("Игрок 1", "Player 1");
        static string LocalPlayerTwoName() => ModText("Игрок 2", "Player 2");

        void Notice(string text) { selNotice = text.Replace("\u24b6", PadConfirmGlyph()); selNoticeUntil = Time.time + 3.5f; }

        void UpdateSeatSelect() {
            var scene = SceneManager.GetActiveScene().name;
            bool active = scene == "SurvivorSelection" && armed != null && armed.Value;
            if (SelectionSeats != active) {
                SelectionSeats = active;
                selPadLocked = selSecondPicked = selReadySent = false;
                selPadPick = selMousePick = Survivor.None;
                if (active) {
                    secondaryRecord = BuildSeatRecord(Survivor.None, LocalPlayerTwoName());
                    selNotice = null;
                    Logger.LogInfo("Seat select: two-seat picker active.");
                } else {
                    secondaryRecord = default;
                }
            }
            if (!active) { DestroySeatNotice(); return; }
            UpdateSeatNotice();

            if (selSecondPicked && !selReadySent && Time.time >= selReadyAt) {
                selReadySent = true;
                selReadyRetries = 0;
                var ready = SurvivorSelectReady.Instance;
                if (ready != null) { KeepStoryHostMarcus(); ready.TogglePlayerReady(); selReadyAt = Time.time + 3f; TwoSeatSession = true; Logger.LogInfo("Seat select: both seats picked, ready sent."); }
            } else if (selReadySent && selReadyRetries < 3 && Time.time >= selReadyAt) {
                // With one local connection a single toggle readies everybody. If the lobby is still not
                // ready a few seconds later, the toggle was lost; send it again instead of leaving both
                // players staring at "not ready".
                var ready = SurvivorSelectReady.Instance;
                selReadyAt = Time.time + 3f;
                if (ready != null && !ready.AreAllClientsReady()) {
                    selReadyRetries++;
                    ready.TogglePlayerReady();
                    Logger.LogInfo("Seat select: lobby still not ready, ready re-sent (" + selReadyRetries + ").");
                } else selReadyRetries = 3;
            }
            if (selPadLocked) return;
            var pad = SelectedPad();
            // Gamepad.current only moves to a pad after its first event has been processed, so the very first
            // press of a pad that was not current yet was lost. Take whichever pad is being used this frame.
            if (!HoltekSelected) {
                foreach (var g in UnityEngine.InputSystem.Gamepad.all) {
                    if (g == null || g is HoltekSmokePad) continue;
                    if (g.buttonSouth.wasPressedThisFrame || g.leftStick.ReadValue().sqrMagnitude > 0.3f || g.dpad.ReadValue().sqrMagnitude > 0.25f) { pad = g; break; }
                }
            }
            if (pad == null) return;
            var dpad = pad.dpad.ReadValue();
            float x = Mathf.Abs(dpad.x) > 0.5f ? dpad.x : pad.leftStick.ReadValue().x;
            if (Mathf.Abs(x) > 0.55f && Time.time >= selStickAt) {
                selStickAt = Time.time + 0.35f;
                var pick = x < 0f ? Survivor.Marcus : Survivor.Tessa;
                if (pick == selMousePick) Notice(ModText("Этот персонаж уже занят Игроком 2", "Player 2 has already picked this character."));
                else if (PlayerData.GetLocal().survivor != pick) {
                    FTF.Netcode.Network.SetPlayerSurvivor(pick);
                    Notice(ModText($"Игрок 1: {SurvivorName(pick)} — Ⓐ подтвердить", $"Player 1: {SurvivorName(pick)} — press Ⓐ to confirm."));
                }
            }
            if (pad.buttonSouth.wasPressedThisFrame) {
                var current = PlayerData.GetLocal().survivor;
                if (current == Survivor.None) {
                    Notice(ModText("Сначала выберите персонажа стиком", "Use the stick to pick a character first."));
                } else if (current == selMousePick) {
                    Notice(ModText("Этот персонаж уже занят Игроком 2 — выберите другого", "Player 2 has already picked this character. Pick the other one."));
                } else {
                    selPadLocked = true;
                    selPadPick = current;
                    Logger.LogInfo("Seat select: pad seat locked " + current + ".");
                    if (selMousePick != Survivor.None) FinishSeatPicks();
                    else Notice(PadPickedLine(current));
                }
            }
        }

        // A mouse click always belongs to the mouse seat, whoever picks first. The pad seat keeps the
        // stock path (stick + A), so each player chooses with their own device, as on two PCs.
        static bool SeatPickPrefix(Survivor survivor) {
            var self = CampaignInputBridge.self;
            if (!SelectionSeats || self == null || survivor == Survivor.None) return true;
            if (self.selSecondPicked) return false;
            // Pad submits are handled in UpdateSeatSelect; only a real mouse click picks for the mouse seat.
            var mouse = UnityEngine.InputSystem.Mouse.current;
            bool clicked = mouse != null && (mouse.leftButton.isPressed || mouse.leftButton.wasReleasedThisFrame || mouse.leftButton.wasPressedThisFrame);
            if (!clicked) return false;
            if (self.selPadLocked && survivor == self.selPadPick) {
                self.Notice(ModText("Этот персонаж уже занят Игроком 1 — выберите другого", "Player 1 has already picked this character. Pick the other one."));
                return false;
            }
            self.selMousePick = survivor;
            secondaryRecord = BuildSeatRecord(survivor, LocalPlayerTwoName());
            self.Logger.LogInfo("Seat select: mouse seat picked " + survivor + ".");
            if (self.selPadLocked) { self.FinishSeatPicks(); return false; }
            // Give the pad seat the other survivor so Ⓐ alone confirms it.
            var other = survivor == Survivor.Tessa ? Survivor.Marcus : Survivor.Tessa;
            try { if (PlayerData.GetLocal().survivor != other) FTF.Netcode.Network.SetPlayerSurvivor(other); } catch (Exception ex) { self.Logger.LogWarning("Seat select: pad pre-pick failed: " + ex.Message); }
            self.RepaintSelection();
            self.Notice(MousePickedLine(survivor, "Ⓐ"));
            return false;
        }

        void FinishSeatPicks() {
            selSecondPicked = true;
            selReadyAt = Time.time + 1.1f;
            secondaryRecord = BuildSeatRecord(selMousePick, LocalPlayerTwoName());
            gamepadCharacter.Value = selPadPick == Survivor.Tessa ? CampaignSeat.Tessa : CampaignSeat.Marcus;
            gamepadCharacter.ConfigFile.Save();
            RepaintSelection();
            Notice(ReadySeatLine());
            Logger.LogInfo("Seat select: mouse seat plays " + selMousePick + ", pad seat plays " + selPadPick + ".");
        }

        // The chapters' two-machine logic is mirrored for a native Marcus + second-seat Tessa (that is how every chapter was
        // played through). When the pad player picks Tessa, the game's own player still becomes Marcus and the second seat
        // Tessa; the devices follow the picks (GamepadCharacter), so each player still plays the survivor they chose.
        void KeepStoryHostMarcus() {
            if (storyHostMarcus == null || !storyHostMarcus.Value) return;
            if (selPadPick != Survivor.Tessa || selMousePick != Survivor.Marcus) return;
            try {
                // Hand Tessa to the second seat first: the lobby refuses a survivor the other player holds.
                secondaryRecord = BuildSeatRecord(Survivor.Tessa, LocalPlayerOneName());
                if (PlayerData.GetLocal().survivor != Survivor.Marcus) FTF.Netcode.Network.SetPlayerSurvivor(Survivor.Marcus);
                if (PlayerData.GetHost().survivor != Survivor.Marcus) {
                    secondaryRecord = BuildSeatRecord(Survivor.Marcus, LocalPlayerTwoName());
                    Logger.LogWarning("Seat select: the lobby kept the pad seat's pick; the game's own player stays Tessa.");
                    return;
                }
                gamepadCharacter.Value = CampaignSeat.Tessa;
                gamepadCharacter.ConfigFile.Save();
                Logger.LogInfo("Seat select: pad seat plays Tessa as the second seat, keyboard seat plays Marcus as the game's own player.");
            } catch (Exception ex) { Logger.LogWarning("Seat select: keeping Marcus as the game's own player failed: " + ex.Message); }
        }

        static PlayerData BuildSeatRecord(Survivor survivor, string name) {
            var record = default(PlayerData);
            var nm = NetworkManager.Singleton;
            if (nm != null && nm.IsListening && FtfNetworkType != null) record = CallLocalPlayerData(nm);
            record.clientID = SyntheticClientId;
            record.survivor = survivor;
            record.name = name;
            return record;
        }

        void RepaintSelection() {
            if (SelectionVisualUpdateMethod == null) return;
            var visuals = UnityEngine.Object.FindObjectsOfType<SelectionSurvivorVisual>();
            foreach (var visual in visuals) {
                try { SelectionVisualUpdateMethod.Invoke(visual, null); } catch (Exception ex) { Logger.LogWarning("Seat select repaint: " + ex.Message); }
            }
        }

        // The hint line is drawn like the screen's own prompts (same TMP font, sprite glyphs and colour as the
        // stock "confirm exit" line), at the top centre. It always says what each player does next; a refused
        // pick replaces it for a few seconds.
        void DrawSeatSelect() { }

        TMPro.TextMeshProUGUI seatNoticeText;
        string padGlyph;

        string PadConfirmGlyph() {
            if (padGlyph != null) return padGlyph;
            try {
                var text = Localize(new UnityEngine.Localization.LocalizedString("Controls", "GetUp"), true);
                var m = text == null ? null : System.Text.RegularExpressions.Regex.Match(text, "<sprite[^>]*>");
                if (m != null && m.Success) padGlyph = m.Value;
            } catch { }
            return padGlyph ?? "\u24b6";
        }

        string ReadySeatLine() {
            string pad = SurvivorName(selPadPick), mouse = SurvivorName(selMousePick);
            return ModText($"Игрок 1: {pad}, Игрок 2: {mouse} — начинаем", $"Player 1: {pad}, Player 2: {mouse} — starting…");
        }

        static string PadPickedLine(Survivor survivor) {
            string name = SurvivorName(survivor);
            return ModText($"Игрок 1: {name}.   Игрок 2 (мышь) — щёлкните по своему персонажу",
                $"Player 1: {name}.   Player 2 (mouse): click your character.");
        }

        static string MousePickedLine(Survivor survivor, string confirm) {
            string name = SurvivorName(survivor);
            Survivor other = OppositeSurvivor(survivor);
            string russianOther = other == Survivor.Tessa ? "Тессу" : "Маркуса";
            string englishOther = other == Survivor.Tessa ? "Tessa" : "Marcus";
            return ModText($"Игрок 2: {name}.   Игрок 1 (геймпад) — {confirm}, чтобы играть за {russianOther}",
                $"Player 2: {name}.   Player 1 (gamepad): press {confirm} to play as {englishOther}.");
        }

        string SeatStatusLine() {
            if (selSecondPicked) return ReadySeatLine();
            if (selPadLocked) return PadPickedLine(selPadPick);
            string confirm = PadConfirmGlyph();
            if (selMousePick != Survivor.None) return MousePickedLine(selMousePick, confirm);
            return ModText($"Игрок 1 (геймпад): стик — выбор, {confirm} — подтвердить.     Игрок 2 (мышь): щёлкните по своему персонажу",
                $"P1 (gamepad): move stick to choose, {confirm} to confirm.   P2 (mouse): click your character.");
        }

        void UpdateSeatNotice() {
            if (seatNoticeText == null) {
                TMPro.TMP_Text style = null;
                foreach (var t in UnityEngine.Object.FindObjectsByType<TMPro.TMP_Text>(FindObjectsInactive.Include, FindObjectsSortMode.None))
                    if (t != null && t.name == "ExitConfirmText") { style = t; break; }
                if (style == null) return;
                var pc = style.GetComponentInParent<Canvas>(true);
                var canvas = pc != null ? pc.rootCanvas : null;
                if (canvas == null) return;
                var go = new GameObject("Split Seat Notice", typeof(RectTransform));
                go.layer = style.gameObject.layer;
                var rt = (RectTransform)go.transform;
                rt.SetParent(canvas.transform, false);
                // Top centre, just under the stock "press when ready" band that slides in after the first pick
                // (the bottom of the screen belongs to the survivors' names).
                rt.anchorMin = rt.anchorMax = new Vector2(0.5f, 1f);
                rt.pivot = new Vector2(0.5f, 1f);
                rt.sizeDelta = new Vector2(1500f, 50f);
                rt.anchoredPosition = new Vector2(0f, -88f);
                var tmp = go.AddComponent<TMPro.TextMeshProUGUI>();
                tmp.font = style.font;
                tmp.fontSharedMaterial = style.fontSharedMaterial;
                tmp.spriteAsset = style.spriteAsset;
                tmp.fontSize = style.fontSize * 0.8f;
                tmp.color = Color.white;
                tmp.alignment = TMPro.TextAlignmentOptions.Center;
                tmp.richText = true;
                tmp.enableWordWrapping = false;
                tmp.raycastTarget = false;
                seatNoticeText = tmp;
                Logger.LogInfo("Seat select: hint line drawn with the screen's own font (" + (style.font != null ? style.font.name : "?") + ").");
            }
            string line = (selNotice != null && Time.time < selNoticeUntil) ? selNotice : SeatStatusLine();
            if (seatNoticeText.text != line) seatNoticeText.text = line;
            seatNoticeText.transform.SetAsLastSibling();
        }

        void DestroySeatNotice() {
            if (seatNoticeText != null) UnityEngine.Object.Destroy(seatNoticeText.gameObject);
            seatNoticeText = null;
        }

        static GUIStyle seatNoticeStyle;
    }
}
