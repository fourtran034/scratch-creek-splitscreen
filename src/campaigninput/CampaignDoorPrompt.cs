using System.Reflection;
using HarmonyLib;
using Unity.Netcode;
using UnityEngine;
using UnityEngine.Localization;

namespace ScratchCreek.LocalCoop {
    // Door.Selected (stock) writes the knock / lock line for the local player's side of the door and never calls
    // base, so the second seat got no door line at all on its half. Recompute the same choice every frame for the
    // second seat from ITS position, without the stock side effects (selected flag, saved text, bypass focus).
    public sealed partial class CampaignInputBridge {
        static readonly FieldInfo DoorKnockableField = AccessTools.Field(typeof(Door), "isKnockable");
        static readonly FieldInfo DoorLockableField = AccessTools.Field(typeof(Door), "isLockable");
        static readonly FieldInfo DoorAxisField = AccessTools.Field(typeof(Door), "kockableAxis");
        static readonly FieldInfo DoorOpenField = AccessTools.Field(typeof(Door), "isOpen");
        static readonly FieldInfo DoorLockedField = AccessTools.Field(typeof(Door), "isLocked");
        static readonly FieldInfo DoorPeepingField = AccessTools.Field(typeof(Door), "isPeeping");
        static readonly FieldInfo DoorClosedTextField = AccessTools.Field(typeof(Door), "closedSelectedContorlsText");
        static readonly FieldInfo DoorUnlockedInsideField = AccessTools.Field(typeof(Door), "closedUnlockedSelectedInsideContorlsText");
        static readonly FieldInfo DoorLockedInsideField = AccessTools.Field(typeof(Door), "closedLockedSelectedInsideContorlsText");
        static bool doorPromptWarned;

        static bool NetBool(FieldInfo f, object o) {
            var v = f == null ? null : f.GetValue(o) as NetworkVariable<bool>;
            return v != null && v.Value;
        }
        static bool PlainBool(FieldInfo f, object o) { return f != null && f.GetValue(o) is bool b && b; }
        static LocalizedString Text(FieldInfo f, object o) { return f == null ? null : f.GetValue(o) as LocalizedString; }

        // Same axis test as Door.IsPlayerInKnockableDirection (outside = knock side); inside is the strict opposite.
        static int DoorSide(Door door, Vector3 p) {
            var axis = DoorAxisField == null ? Door.AxisDirection.Z_Positive : (Door.AxisDirection)DoorAxisField.GetValue(door);
            var d = door.transform.position;
            float delta;
            switch (axis) {
                case Door.AxisDirection.X_Positive: delta = p.x - d.x; break;
                case Door.AxisDirection.X_Negative: delta = d.x - p.x; break;
                case Door.AxisDirection.Y_Positive: delta = p.y - d.y; break;
                case Door.AxisDirection.Y_Negative: delta = d.y - p.y; break;
                case Door.AxisDirection.Z_Positive: delta = p.z - d.z; break;
                default: delta = d.z - p.z; break;
            }
            return delta > 0f ? 1 : (delta < 0f ? -1 : 0);
        }

        static string lastDoorDiag;
        static LocalizedString DoorPromptFor(Door door, Vector3 position) {
            try {
                var r = DoorPromptCore(door, position, out var diag);
                diag = door.name + " " + diag + " -> " + (r == null ? "none" : (r.TableEntryReference.ToString()));
                if (Verbose && diag != lastDoorDiag) { lastDoorDiag = diag; self?.Logger.LogInfo("Tessa door prompt: " + diag + "."); }
                return r;
            } catch (System.Exception ex) {
                if (!doorPromptWarned) { doorPromptWarned = true; self?.Logger.LogWarning("Second-seat door prompt failed: " + ex.Message); }
                return null;
            }
        }
            static LocalizedString DoorPromptCore(Door door, Vector3 position, out string diag) {
            bool open = NetBool(DoorOpenField, door);
            int side = DoorSide(door, position);
            bool peeping = NetBool(DoorPeepingField, door);
            bool knockable = PlainBool(DoorKnockableField, door);
            bool lockable = PlainBool(DoorLockableField, door);
            var selected = PromptTextField == null ? null : PromptTextField.GetValue(door) as LocalizedString;
            var closed = Text(DoorClosedTextField, door);
            var unlockedInside = Text(DoorUnlockedInsideField, door);
            diag = "open=" + open + " side=" + side + " peep=" + peeping + " knock=" + knockable + " lock=" + lockable +
                   " sel=" + !EmptyLocalized(selected) + " closed=" + !EmptyLocalized(closed) + " inside=" + !EmptyLocalized(unlockedInside) +
                   " axis=" + (DoorAxisField == null ? "?" : DoorAxisField.GetValue(door).ToString()) + " doorPos=" + door.transform.position + " p=" + position;
            if (peeping && side > 0) return null;
            if (open) return EmptyLocalized(selected) ? null : selected;
            if (knockable && side > 0 && !EmptyLocalized(closed)) return closed;
            if (knockable && lockable && side < 0 && !EmptyLocalized(unlockedInside))
                return NetBool(DoorLockedField, door) ? Text(DoorLockedInsideField, door) : unlockedInside;
            return null;
        }
    }
}
