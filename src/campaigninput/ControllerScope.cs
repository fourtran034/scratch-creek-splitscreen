using System;

namespace ScratchCreek.LocalCoop;

internal static class ControllerScope<T> where T : class
{
	internal readonly struct Lease
	{
		public readonly T Previous;

		public readonly bool Entered;

		internal Lease(T previous)
		{
			Previous = previous;
			Entered = true;
		}
	}

	[ThreadStatic]
	private static T current;

	internal static T Current
	{
		get
		{
			return current;
		}
		set
		{
			current = value;
		}
	}

	internal static Lease Enter()
	{
		Lease result = new Lease(current);
		current = null;
		return result;
	}

	internal static void Exit(Lease lease)
	{
		if (lease.Entered)
		{
			current = lease.Previous;
		}
	}
}
