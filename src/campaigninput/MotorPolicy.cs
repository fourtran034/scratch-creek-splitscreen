namespace ScratchCreek.LocalCoop;

internal static class MotorPolicy
{
	internal static bool CanRoute(bool optedIn, bool localLoopbackHost, bool distinctRoleBindings, bool expectedSecondaryInstance, bool bothSpawned, bool bothOwnedByLocalClient, bool nativeInputPresent, bool isolatedInteractionCallbacks, bool bridgeRoleDefined)
	{
		return optedIn && localLoopbackHost && distinctRoleBindings && expectedSecondaryInstance && bothSpawned && bothOwnedByLocalClient && nativeInputPresent && isolatedInteractionCallbacks && bridgeRoleDefined;
	}
}
