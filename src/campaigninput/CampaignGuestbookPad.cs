using System;
using System.Reflection;
using HarmonyLib;
using TMPro;
using UnityEngine;
using UnityEngine.InputSystem;

namespace ScratchCreek.LocalCoop {
    // Guest book in split-screen. Stock writes it with the keyboard of the player's own PC: every key press writes
    // the next letter of a preset date/name, the message is free text. In one process the keyboard may belong to the
    // partner, so:
    //  - a reader on a gamepad writes with A/X (hold = keeps writing): date, name, then a short preset message;
    //    the text fields are kept unfocused so the partner's keys do not type into the book;
    //  - a reader on the keyboard gets the first unfinished field focused again (paging with the arrows dropped the
    //    focus and needed a mouse click on the field).
    public sealed partial class CampaignInputBridge {
        static readonly FieldInfo GbDateField = AccessTools.Field(typeof(GuestbookInputFields), "dateField");
        static readonly FieldInfo GbNameField = AccessTools.Field(typeof(GuestbookInputFields), "nameField");
        static readonly FieldInfo GbBody = AccessTools.Field(typeof(GuestbookInputFields), "body");
        static readonly FieldInfo GbDateDone = AccessTools.Field(typeof(GuestbookInputFields), "dateCompleted");
        static readonly FieldInfo GbNameDone = AccessTools.Field(typeof(GuestbookInputFields), "nameCompleted");
        static readonly FieldInfo GbEditable = AccessTools.Field(typeof(GuestbookInputFields), "fieldsEditable");
        static readonly FieldInfo GbAllDone = AccessTools.Field(typeof(GuestbookInputFields), "allFieldsCompleted");
        static readonly MethodInfo GbDateInput = AccessTools.Method(typeof(GuestbookInputFields), "ValidateDateInput");
        static readonly MethodInfo GbNameInput = AccessTools.Method(typeof(GuestbookInputFields), "ValidateNameInput");
        static readonly MethodInfo GbDateSelected = AccessTools.Method(typeof(GuestbookInputFields), "OnDateSelected");
        static readonly MethodInfo GbNameSelected = AccessTools.Method(typeof(GuestbookInputFields), "OnNameSelected");
        static GuestbookInputFields gbFields;
        static float gbNextChar;
        static bool gbHeld, gbLogged;
        static int gbBodyIndex;

        void UpdateGuestbook() {
            if (!SplitView.Present || !(openBook is GuestBook) || !BookIsOpen()) { gbHeld = false; return; }
            if (gbFields == null || !gbFields.isActiveAndEnabled) {
                gbFields = null;
                foreach (var f in UnityEngine.Object.FindObjectsByType<GuestbookInputFields>(FindObjectsSortMode.None))
                    if (f != null && f.isActiveAndEnabled) { gbFields = f; break; }
                if (gbFields == null) return;
            }
            try {
                if (!(bool)GbEditable.GetValue(gbFields)) return;
                bool allDone = (bool)GbAllDone.GetValue(gbFields);
                var date = GbDateField.GetValue(gbFields) as TMP_InputField;
                var name = GbNameField.GetValue(gbFields) as TMP_InputField;
                var body = GbBody.GetValue(gbFields) as TMP_InputField;
                if (date == null || name == null || body == null) return;
                bool dateDone = (bool)GbDateDone.GetValue(gbFields), nameDone = (bool)GbNameDone.GetValue(gbFields);
                var current = !dateDone ? date : !nameDone ? name : body;
                if (!current.gameObject.activeInHierarchy) return; // the writing page is not shown
                var pad = ReaderGamepad();
                if (pad == null) {
                    if (allDone) return;
                    // Keyboard reader: keep the unfinished field focused, as right after opening the book.
                    if (!date.isFocused && !name.isFocused && !body.isFocused && current.interactable) current.ActivateInputField();
                    return;
                }
                if (date.isFocused) date.DeactivateInputField();
                if (name.isFocused) name.DeactivateInputField();
                if (body.isFocused) body.DeactivateInputField();
                bool held = pad.buttonSouth.isPressed || pad.buttonWest.isPressed;
                bool fresh = held && !gbHeld;
                gbHeld = held;
                if (!held || (!fresh && Time.unscaledTime < gbNextChar)) return;
                gbNextChar = Time.unscaledTime + (fresh ? 0.25f : 0.055f);
                if (!gbLogged) { gbLogged = true; self?.Logger.LogInfo("Guest book written with the reader's gamepad."); }
                // Same as a click into the field: the "...." placeholder goes away before the first letter.
                if (!dateDone) { GbDateSelected.Invoke(gbFields, new object[] { "" }); GbDateInput.Invoke(gbFields, new object[] { date.text, date.text.Length, 'a' }); return; }
                if (!nameDone) { GbNameSelected.Invoke(gbFields, new object[] { "" }); GbNameInput.Invoke(gbFields, new object[] { name.text, name.text.Length, 'a' }); return; }
                var msg = GuestbookMessage();
                if (body.text.Trim('.', ' ').Length == 0) body.text = "";
                if (body.text.Length >= msg.Length) { if (!allDone) gbFields.CheckAllFieldsCompleted(); return; }
                if (allDone && !msg.StartsWith(body.text, StringComparison.Ordinal)) return;
                char c = msg.StartsWith(body.text, StringComparison.Ordinal) ? msg[body.text.Length] : msg[gbBodyIndex++ % msg.Length];
                body.text += c; // onValueChanged runs the stock completion check
                if (c != ' ') AudioManager.Instance?.PlayAudioWithKey("writing");
            } catch (Exception ex) { WarnOnce("Guest book gamepad writing failed: " + (ex.InnerException ?? ex).Message); }
        }

        Gamepad ReaderGamepad() {
            var devices = bookBySecondary ? otherWritten : written;
            if (devices == null) return null;
            foreach (var d in devices) if (d is Gamepad g && !(d is HoltekSmokePad) && g.added) return g;
            return null;
        }

        static string GuestbookMessage() => ModText("Спасибо за гостеприимство!", "Thank you for having us!");
    }
}
