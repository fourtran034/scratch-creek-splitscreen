namespace SeatRouting;

internal readonly struct DevicePlan
{
	public bool Eligible { get; }

	public DeviceMask Mask { get; }

	internal DevicePlan(DeviceMask mask)
	{
		Eligible = true;
		Mask = mask;
	}
}
