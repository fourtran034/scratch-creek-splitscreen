# Known limitations

- **Controllers:** development testing used a virtual Xbox 360 controller. Physical controllers and raw HID settings were not independently verified. A standard XInput controller does not need ViGEmBus. Two gamepads are unsupported: use one gamepad plus keyboard and mouse.
- **Game versions:** startup was verified on Steam build `24065593` (Unity `6000.0.78f1`). Game updates may break compatibility. Other display setups and mod combinations have not been independently tested.
- **Campaign coverage:** development testing covered all seven chapters and the credits, using test shortcuts in some sections. A full uninterrupted playthrough has not been verified.
- **Shared UI and audio:** the pause menu covers both halves. The phone's no-network indicator is shared, which can affect message timing. Both players hear one audio mix.
- **Online play:** with default settings, the stock Invite Friend button remains separate. Public matchmaking was not verified on the release build.
