using System;

namespace SeatRouting;

[Flags]
internal enum DeviceMask
{
	None = 0,
	Keyboard = 1,
	Mouse = 2,
	Gamepad = 4
}
