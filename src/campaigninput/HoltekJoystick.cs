using System;
using System.Collections.Generic;
using UnityEngine;
using UnityEngine.InputSystem;
using UnityEngine.InputSystem.Controls;
using UnityEngine.InputSystem.Layouts;
using UnityEngine.InputSystem.LowLevel;
using UnityEngine.InputSystem.Utilities;

namespace ScratchCreek.LocalCoop;

internal sealed class HoltekJoystick : IDisposable
{
	private struct Axis
	{
		public AxisControl Control;

		public float Center;

		public float Plus;

		public float Minus;

		public float Scale(float v)
		{
			double num = (double)v - (double)Center;
			double num2 = (double)Plus - (double)Center;
			bool num3 = num > 0.0 == num2 > 0.0;
			double num4 = (num3 ? num2 : ((double)Minus - (double)Center));
			return (num3 ? 1f : (-1f)) * Mathf.Clamp01((float)((System.Math.Abs(num / num4) - 0.10000000149011612) / 0.8999999761581421));
		}
	}

	private const string Layout = "ScratchCreekHoltekSmokePad";

	private const float Throw = 0.05f;

	private const float Dead = 0.1f;

	private static readonly string[] Positive = new string[4] { "LEFT stick RIGHT", "LEFT stick UP", "RIGHT stick RIGHT", "RIGHT stick UP" };

	private static readonly string[] Negative = new string[4] { "LEFT stick LEFT", "LEFT stick DOWN", "RIGHT stick LEFT", "RIGHT stick DOWN" };

	private readonly Action<string> log;

	private readonly List<Axis> centered = new List<Axis>();

	private readonly List<Axis> choices = new List<Axis>();

	private readonly Axis[] axes = new Axis[4];

	private Joystick device;

	private HoltekSmokePad pad;

	private Axis pending;

	private ulong stamp;

	private ulong captureStamp;

	private ulong barrier;

	private int step;

	private int choice;

	private int knownCandidates = -1;

	private bool wizard;

	private bool calibrated;

	private bool wantOpposite;

	private bool output;

	private bool ownsLayout;

	private bool disposed;

	private Vector2 lastMove;

	private Vector2 lastLook;

	public string Message { get; private set; } = "Waiting for one HID joystick (sticks only) or a standard gamepad.";


	public Gamepad Usable
	{
		get
		{
			if (disposed || !output || !calibrated || wizard || !Application.isFocused || device == null || !((InputDevice)device).added || !((InputDevice)device).enabled || pad == null || !((InputDevice)pad).added || !((InputDevice)pad).enabled)
			{
				return null;
			}
			return (Gamepad)(object)pad;
		}
	}

	public HoltekJoystick(Action<string> log)
	{
		//IL_0041: Unknown result type (might be due to invalid IL or missing references)
		//IL_0052: Unknown result type (might be due to invalid IL or missing references)
		this.log = log;
		InputSystem.onEvent += (Action<InputEventPtr, InputDevice>)OnEvent;
		InputSystem.onDeviceChange += OnDeviceChange;
		Application.focusChanged += OnFocus;
	}

	private static string Normalized(string value)
	{
		return value?.TrimEnd(' ', '\t', '\0');
	}

	private static bool Candidate(InputDevice d)
	{
		//IL_0011: Unknown result type (might be due to invalid IL or missing references)
		//IL_0016: Unknown result type (might be due to invalid IL or missing references)
		if (d is Joystick && d.native)
		{
			InputDeviceDescription description = d.description;
			if (Normalized((description).interfaceName) == "HID")
			{
				return (Normalized(((InputControl)d).layout) ?? string.Empty).StartsWith("HID::", StringComparison.Ordinal);
			}
		}
		return false;
	}

	private static string Describe(InputDevice d)
	{
		//IL_0001: Unknown result type (might be due to invalid IL or missing references)
		//IL_0006: Unknown result type (might be due to invalid IL or missing references)
		InputDeviceDescription description = d.description;
		string text = Normalized((description).product);
		if (!string.IsNullOrEmpty(text))
		{
			return text;
		}
		return Normalized(((InputControl)d).layout);
	}

	private static Joystick Find(out int candidates)
	{
		//IL_0005: Unknown result type (might be due to invalid IL or missing references)
		//IL_000a: Unknown result type (might be due to invalid IL or missing references)
		//IL_000d: Unknown result type (might be due to invalid IL or missing references)
		//IL_0012: Unknown result type (might be due to invalid IL or missing references)
		//IL_0042: Unknown result type (might be due to invalid IL or missing references)
		//IL_0048: Expected O, but got Unknown
		candidates = 0;
		Joystick val = null;
		var enumerator = InputSystem.devices.GetEnumerator();
		try
		{
			while (enumerator.MoveNext())
			{
				InputDevice current = enumerator.Current;
				if (Candidate(current) && current.added)
				{
					if (++candidates > 1)
					{
						return null;
					}
					val = (Joystick)current;
				}
			}
		}
		finally
		{
			((IDisposable)enumerator).Dispose();
		}
		if (val == null || !((InputDevice)val).enabled)
		{
			return null;
		}
		return val;
	}

	public void Tick(bool mayCalibrate, bool mayOutput)
	{
		//IL_0298: Unknown result type (might be due to invalid IL or missing references)
		//IL_02ef: Unknown result type (might be due to invalid IL or missing references)
		//IL_02f7: Unknown result type (might be due to invalid IL or missing references)
		//IL_02f8: Unknown result type (might be due to invalid IL or missing references)
		//IL_02ff: Unknown result type (might be due to invalid IL or missing references)
		//IL_0301: Unknown result type (might be due to invalid IL or missing references)
		//IL_0306: Unknown result type (might be due to invalid IL or missing references)
		//IL_0317: Unknown result type (might be due to invalid IL or missing references)
		//IL_0318: Unknown result type (might be due to invalid IL or missing references)
		//IL_031e: Unknown result type (might be due to invalid IL or missing references)
		//IL_0320: Unknown result type (might be due to invalid IL or missing references)
		//IL_02ab: Unknown result type (might be due to invalid IL or missing references)
		//IL_02be: Unknown result type (might be due to invalid IL or missing references)
		//IL_02d2: Unknown result type (might be due to invalid IL or missing references)
		//IL_0279: Unknown result type (might be due to invalid IL or missing references)
		//IL_027e: Unknown result type (might be due to invalid IL or missing references)
		//IL_027f: Unknown result type (might be due to invalid IL or missing references)
		//IL_0281: Unknown result type (might be due to invalid IL or missing references)
		//IL_0286: Unknown result type (might be due to invalid IL or missing references)
		//IL_0288: Unknown result type (might be due to invalid IL or missing references)
		if (disposed)
		{
			return;
		}
		int candidates;
		Joystick val = Find(out candidates);
		if (val != null && device != val)
		{
			knownCandidates = candidates;
			Forget();
			device = val;
			Say("HID gamepad found: " + Describe((InputDevice)(object)val) + ". F6: calibrate; F10: cancel.");
		}
		else if (candidates > 1)
		{
			knownCandidates = candidates;
			Forget();
			Say("Two or more HID joysticks detected; keep only one connected.");
		}
		else if (device == null)
		{
			knownCandidates = candidates;
			Say("Waiting for one HID joystick (sticks only) or a standard gamepad.");
		}
		if (device == null || !Application.isFocused || (!mayCalibrate && !mayOutput))
		{
			Disarm();
			return;
		}
		if (!mayCalibrate)
		{
			CancelWizard();
		}
		Keyboard current = Keyboard.current;
		if (mayCalibrate && current != null)
		{
			if (wizard && ((ButtonControl)current.f10Key).wasPressedThisFrame)
			{
				CancelWizard();
				Say("Canceled. F6: restart calibration.");
			}
			else if (((ButtonControl)current.f6Key).wasPressedThisFrame)
			{
				Capture();
			}
			else if (wizard && choices.Count > 1 && ((ButtonControl)current.f7Key).wasPressedThisFrame)
			{
				choice = (choice + 1) % choices.Count;
				ShowChoice();
			}
		}
		if (!mayOutput || !calibrated || wizard)
		{
			Disarm();
			return;
		}
		if (pad != null && (!((InputDevice)pad).added || !((InputDevice)pad).enabled))
		{
			Disarm();
		}
		if (!output)
		{
			output = true;
			barrier = stamp;
			Say("Move both sticks a little and let go to arm.");
		}
		if (!ReadSticks(out var move, out var look))
		{
			Disarm();
			return;
		}
		if (pad == null)
		{
			if (stamp == barrier || (move).sqrMagnitude != 0f || (look).sqrMagnitude != 0f)
			{
				return;
			}
			if (!ownsLayout)
			{
				foreach (string item in InputSystem.ListLayouts())
				{
					if (string.Equals(item, "ScratchCreekHoltekSmokePad", StringComparison.OrdinalIgnoreCase))
					{
						Disarm();
						Say("Virtual layout already in use; input refused.");
						return;
					}
				}
				InputSystem.RegisterLayout<HoltekSmokePad>("ScratchCreekHoltekSmokePad", (InputDeviceMatcher?)null);
				ownsLayout = true;
			}
			pad = (HoltekSmokePad)(object)InputSystem.AddDevice("ScratchCreekHoltekSmokePad", (string)null, (string)null);
			lastMove = (lastLook = Vector2.zero);
			Say("HID gamepad ready: movement and look. Use the keyboard for prompts.");
		}
		if (move.x != lastMove.x || move.y != lastMove.y || look.x != lastLook.x || look.y != lastLook.y)
		{
			InputSystem.QueueStateEvent<GamepadState>((InputDevice)(object)pad, new GamepadState
			{
				leftStick = move,
				rightStick = look
			}, -1.0);
			lastMove = move;
			lastLook = look;
		}
	}

	private void Capture()
	{
		//IL_00a0: Unknown result type (might be due to invalid IL or missing references)
		//IL_00a5: Unknown result type (might be due to invalid IL or missing references)
		//IL_00a8: Unknown result type (might be due to invalid IL or missing references)
		//IL_00ad: Unknown result type (might be due to invalid IL or missing references)
		//IL_00d1: Unknown result type (might be due to invalid IL or missing references)
		//IL_00d6: Unknown result type (might be due to invalid IL or missing references)
		if (!wizard)
		{
			calibrated = false;
			Array.Clear(axes, 0, axes.Length);
			Disarm();
			wizard = true;
			step = 0;
			captureStamp = stamp;
			Say("Wiggle both sticks, let go, then press F6 to record center.");
			return;
		}
		if (choices.Count > 1)
		{
			SelectChoice();
			return;
		}
		if (captureStamp == stamp)
		{
			Say("No new HID input. Move as prompted and press F6 again.");
			return;
		}
		captureStamp = stamp;
		if (centered.Count == 0)
		{
			var enumerator = ((InputDevice)device).allControls.GetEnumerator();
			try
			{
				while (enumerator.MoveNext())
				{
					InputControl current = enumerator.Current;
					AxisControl val = (AxisControl)(object)((current is AxisControl) ? current : null);
					if (val != null && !(val is ButtonControl) && !((InputControl)val).synthetic)
					{
						InputStateBlock stateBlock = ((InputControl)val).stateBlock;
						if ((stateBlock).sizeInBits > 1 && Read(val, out var v))
						{
							centered.Add(new Axis
							{
								Control = val,
								Center = v
							});
						}
					}
				}
			}
			finally
			{
				((IDisposable)enumerator).Dispose();
			}
			if (centered.Count < 4)
			{
				CancelWizard();
				Say("Fewer than four analog axes. No gamepad emulated.");
			}
			else
			{
				Prompt();
			}
			return;
		}
		if (step == 4)
		{
			if (!ReadSticks(out var move, out var look) || (move).sqrMagnitude != 0f || (look).sqrMagnitude != 0f)
			{
				Say("Release BOTH sticks, then press F6 to verify neutral.");
				return;
			}
			CancelWizard();
			calibrated = true;
			Say("Four axes calibrated. First test: Marcus on keyboard, Tessa on the HID gamepad.");
			return;
		}
		if (wantOpposite)
		{
			if (!Read(pending.Control, out var v2) || Mathf.Abs(v2 - pending.Center) < 0.05f || v2 > pending.Center == pending.Plus > pending.Center)
			{
				Say("Hold " + Negative[step] + " fully, then F6.");
				return;
			}
			pending.Minus = v2;
			axes[step++] = pending;
			wantOpposite = false;
			if (step == 4)
			{
				Say("Release BOTH sticks, then press F6.");
			}
			else
			{
				Prompt();
			}
			return;
		}
		foreach (Axis item2 in centered)
		{
			if (!Overlaps(item2.Control) && Read(item2.Control, out var v3) && !(Mathf.Abs(v3 - item2.Center) < 0.05f))
			{
				Axis item = item2;
				item.Plus = v3;
				choices.Add(item);
			}
		}
		if (choices.Count == 0)
		{
			Prompt();
			return;
		}
		choice = 0;
		if (choices.Count == 1)
		{
			SelectChoice();
		}
		else
		{
			ShowChoice();
		}
	}

	private void Prompt()
	{
		Say("Center other axes; hold " + Positive[step] + " fully, then F6.");
	}

	private void ShowChoice()
	{
		Say("Axis " + (choice + 1) + "/" + choices.Count + ": " + ((InputControl)choices[choice].Control).name + ". F7 next, F6 choose.");
	}

	private void SelectChoice()
	{
		pending = choices[choice];
		choices.Clear();
		wantOpposite = true;
		captureStamp = stamp;
		Say("Hold " + Negative[step] + " fully, then F6.");
	}

	private bool Overlaps(AxisControl c)
	{
		//IL_0001: Unknown result type (might be due to invalid IL or missing references)
		//IL_0006: Unknown result type (might be due to invalid IL or missing references)
		//IL_0031: Unknown result type (might be due to invalid IL or missing references)
		//IL_0036: Unknown result type (might be due to invalid IL or missing references)
		InputStateBlock stateBlock = ((InputControl)c).stateBlock;
		ulong num = (ulong)((long)(stateBlock).byteOffset * 8L + (stateBlock).bitOffset);
		for (int i = 0; i < step; i++)
		{
			InputStateBlock stateBlock2 = ((InputControl)axes[i].Control).stateBlock;
			ulong num2 = (ulong)((long)(stateBlock2).byteOffset * 8L + (stateBlock2).bitOffset);
			if (num < num2 + (stateBlock2).sizeInBits && num2 < num + (stateBlock).sizeInBits)
			{
				return true;
			}
		}
		return false;
	}

	private static bool Read(AxisControl a, out float v)
	{
		v = ((InputControl<float>)(object)a).ReadUnprocessedValue();
		if (!float.IsNaN(v))
		{
			return !float.IsInfinity(v);
		}
		return false;
	}

	private bool ReadSticks(out Vector2 move, out Vector2 look)
	{
		//IL_0002: Unknown result type (might be due to invalid IL or missing references)
		//IL_0007: Unknown result type (might be due to invalid IL or missing references)
		//IL_0008: Unknown result type (might be due to invalid IL or missing references)
		//IL_000a: Unknown result type (might be due to invalid IL or missing references)
		//IL_000f: Unknown result type (might be due to invalid IL or missing references)
		//IL_0011: Unknown result type (might be due to invalid IL or missing references)
		//IL_00a5: Unknown result type (might be due to invalid IL or missing references)
		//IL_00aa: Unknown result type (might be due to invalid IL or missing references)
		//IL_00d4: Unknown result type (might be due to invalid IL or missing references)
		//IL_00d9: Unknown result type (might be due to invalid IL or missing references)
		move = (look = Vector2.zero);
		if (!Read(axes[0].Control, out var v) || !Read(axes[1].Control, out var v2) || !Read(axes[2].Control, out var v3) || !Read(axes[3].Control, out var v4))
		{
			return false;
		}
		move = new Vector2(axes[0].Scale(v), axes[1].Scale(v2));
		look = new Vector2(axes[2].Scale(v3), axes[3].Scale(v4));
		return true;
	}

	private void Say(string s)
	{
		if (Message != s)
		{
			Message = s;
			log?.Invoke(s);
		}
	}

	private void OnEvent(InputEventPtr ev, InputDevice d)
	{
		if (d == device && device != null && !(ev).handled && ((ev).IsA<StateEvent>() || (ev).IsA<DeltaStateEvent>()))
		{
			stamp++;
		}
	}

	private void OnFocus(bool focused)
	{
		if (!focused)
		{
			Disarm();
		}
	}

	private void OnDeviceChange(InputDevice d, InputDeviceChange change)
	{
		//IL_0012: Unknown result type (might be due to invalid IL or missing references)
		//IL_0014: Invalid comparison between Unknown and I4
		//IL_0016: Unknown result type (might be due to invalid IL or missing references)
		//IL_0018: Invalid comparison between Unknown and I4
		//IL_0021: Unknown result type (might be due to invalid IL or missing references)
		//IL_0023: Invalid comparison between Unknown and I4
		//IL_0025: Unknown result type (might be due to invalid IL or missing references)
		//IL_0028: Invalid comparison between Unknown and I4
		//IL_002a: Unknown result type (might be due to invalid IL or missing references)
		//IL_002c: Invalid comparison between Unknown and I4
		//IL_002e: Unknown result type (might be due to invalid IL or missing references)
		//IL_0030: Invalid comparison between Unknown and I4
		//IL_0032: Unknown result type (might be due to invalid IL or missing references)
		//IL_0034: Invalid comparison between Unknown and I4
		if (d == device || Candidate(d))
		{
			if ((int)change == 1 || (int)change == 2)
			{
				Forget();
			}
			else if ((int)change == 8 || (int)change == 9 || (int)change == 4 || (int)change == 5 || (int)change == 3)
			{
				Disarm();
			}
		}
	}

	private void CancelWizard()
	{
		wizard = (wantOpposite = false);
		centered.Clear();
		choices.Clear();
	}

	private void Disarm()
	{
		output = false;
		HoltekSmokePad holtekSmokePad = pad;
		pad = null;
		if (holtekSmokePad != null && ((InputDevice)holtekSmokePad).added)
		{
			InputSystem.RemoveDevice((InputDevice)(object)holtekSmokePad);
		}
	}

	private void Suspend()
	{
		CancelWizard();
		Disarm();
	}

	private void Forget()
	{
		device = null;
		calibrated = false;
		Array.Clear(axes, 0, axes.Length);
		Suspend();
	}

	public void Dispose()
	{
		//IL_0010: Unknown result type (might be due to invalid IL or missing references)
		//IL_0021: Unknown result type (might be due to invalid IL or missing references)
		if (!disposed)
		{
			disposed = true;
			InputSystem.onEvent -= (Action<InputEventPtr, InputDevice>)OnEvent;
			InputSystem.onDeviceChange -= OnDeviceChange;
			Application.focusChanged -= OnFocus;
			Forget();
			if (ownsLayout)
			{
				InputSystem.RemoveLayout("ScratchCreekHoltekSmokePad");
			}
		}
	}
}
