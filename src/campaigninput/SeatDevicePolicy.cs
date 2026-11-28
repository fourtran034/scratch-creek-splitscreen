namespace SeatRouting;

internal static class SeatDevicePolicy
{
	public static DevicePlan Plan(bool optedIn, bool isLocallyOwned, bool isSpawned, bool isVerifiedLocalOnlySession, bool isMarcus, bool isTessa, bool gamepadIsMarcus, bool hasKeyboard, bool hasMouse, bool hasGamepad)
	{
		if (!optedIn || !isLocallyOwned || !isSpawned || !isVerifiedLocalOnlySession || isMarcus == isTessa)
		{
			return default(DevicePlan);
		}
		return new DevicePlan((isMarcus != gamepadIsMarcus) ? ((hasKeyboard ? DeviceMask.Keyboard : DeviceMask.None) | (hasMouse ? DeviceMask.Mouse : DeviceMask.None)) : (hasGamepad ? DeviceMask.Gamepad : DeviceMask.None));
	}
}
