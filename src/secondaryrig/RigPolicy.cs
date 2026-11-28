namespace ScratchCreek.SecondaryRig;

internal static class RigPolicy
{
	internal static Plan Decide(State state, long attempted, long epoch, bool enabled, bool occupied, bool intact)
	{
		if (state == State.Live && (attempted != epoch || !enabled || !intact))
		{
			return Plan.Remove;
		}
		if (state == State.Spent && enabled && !occupied && epoch > attempted)
		{
			return Plan.Prepare;
		}
		return Plan.Wait;
	}

	internal static bool MayBind(State state, long attempted, long epoch, bool enabled, bool occupied)
	{
		if (state == State.Preparing && attempted == epoch && enabled)
		{
			return !occupied;
		}
		return false;
	}
}
