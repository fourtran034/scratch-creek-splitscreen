using Unity.Netcode;
using UnityEngine;

namespace ScratchCreek.LocalCoop {
    // The one place that knows which character each seat plays. The native client plays the survivor it
    // picked; the secondary seat plays the other one. Nothing else may assume "second seat = Tessa":
    // the game binds stock roles by PlayerData.survivor (SetupPlayers: Male -> marcusTransfrom, anything
    // else -> tessaTransfrom), so two actors can never share a survivor.
    public sealed partial class CampaignInputBridge {
        internal static bool IsPlayableSurvivor(Survivor survivor) =>
            survivor == Survivor.Marcus || survivor == Survivor.Tessa;

        internal static Survivor OppositeSurvivor(Survivor survivor) =>
            survivor == Survivor.Marcus ? Survivor.Tessa :
            survivor == Survivor.Tessa ? Survivor.Marcus : Survivor.None;

        internal static string SurvivorLabel(Survivor survivor) =>
            survivor == Survivor.Marcus ? "Marcus" : survivor == Survivor.Tessa ? "Tessa" : "Player 2";

        // CarInteractableSeat.SetSittingSurvivorServerRpc(int): 0 none, 1 Male, 2 Female.
        internal static int SittingCode(Survivor survivor) =>
            survivor == Survivor.Marcus ? 1 : survivor == Survivor.Tessa ? 2 : 0;

        internal static Transform ActorOf(GameplayManager gm, Survivor survivor) =>
            gm == null ? null : survivor == Survivor.Marcus ? gm.marcusTransfrom :
            survivor == Survivor.Tessa ? gm.tessaTransfrom : null;

        // Actor of the secondary seat; null until its record is cached or while that actor is missing.
        internal static Transform SecondaryActor(GameplayManager gm) => ActorOf(gm, secondaryRecord.survivor);

        // NetworkManager.LocalClientId answers the synthetic id while the secondary setup pass is on
        // the stack. Callers that need the real native client read it through here.
        internal static ulong RealLocalClientId(NetworkManager nm) {
            var wasActive = SecondarySetupActive;
            SecondarySetupActive = false;
            try { return nm.LocalClientId; }
            finally { SecondarySetupActive = wasActive; }
        }
    }
}
