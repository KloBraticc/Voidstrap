using System;
using System.Runtime.InteropServices;
using System.Threading;
using System.Threading.Tasks;

namespace Voidstrap.Integrations;

internal static partial class DualSenseFeedback
{
    internal const string XboxDeviceId = "xbox";
    private const string XboxName = "Xbox";
    private const int XInputSlots = 4;
    private const int XboxTickMs = 10;

    private static bool IsXbox(string id) => string.Equals(id, XboxDeviceId, StringComparison.OrdinalIgnoreCase);

    private static bool XboxConnected() => FindXInputSlot() >= 0 || XboxPad.FindGamepad() != null;

    private static async Task<PreviewResult> PreviewXboxAsync(Func<Presets> readPresets, string deviceId, CancellationToken token)
    {
        XboxPad? pad = await XboxPad.OpenAsync(token).ConfigureAwait(false);
        if (pad == null)
            return PreviewResult.NoController;
        try
        {
            bool connected = await UpdateXboxAsync(pad, () =>
            {
                Presets current = readPresets();
                return string.Equals(current.DeviceId, deviceId, StringComparison.OrdinalIgnoreCase) ? current : null;
            }, token).ConfigureAwait(false);
            return connected ? PreviewResult.Stopped : PreviewResult.Failed;
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested)
        {
            return PreviewResult.Stopped;
        }
        catch (Exception ex) when (ex is COMException or InvalidOperationException)
        {
            return PreviewResult.Failed;
        }
        finally
        {
            pad.Reset();
        }
    }

    private static async Task<bool> RunXboxAsync(Func<Presets?> readCurrentPresets, CancellationToken token)
    {
        XboxPad? pad = await XboxPad.OpenAsync(token).ConfigureAwait(false);
        if (pad == null)
            return false;
        try
        {
            await UpdateXboxAsync(pad, readCurrentPresets, token).ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is COMException or InvalidOperationException) { }
        finally
        {
            pad.Reset();
        }
        return true;
    }

    private static async Task<bool> UpdateXboxAsync(XboxPad pad, Func<Presets?> readCurrentPresets, CancellationToken token)
    {
        FeedbackState state = new();
        TriggerMotor left = new();
        TriggerMotor right = new();
        while (readCurrentPresets() is { } presets)
        {
            token.ThrowIfCancellationRequested();
            if (!pad.TryRead(out byte leftValue, out byte rightValue))
                return false;
            long now = Environment.TickCount64;
            Output output = state.Update(presets, presets.RumbleEnabled ? (leftValue, rightValue) : null, now);
            pad.Apply(new(
                output.LowMotor / 255.0,
                output.HighMotor / 255.0,
                left.Update(presets.Left, leftValue, now),
                right.Update(presets.Right, rightValue, now)));
            await Task.Delay(XboxTickMs, token).ConfigureAwait(false);
        }
        return true;
    }

    private sealed class TriggerMotor
    {
        private const int ClickMs = 70;
        private bool _pulled;
        private long _clickUntil;

        public double Update(Trigger trigger, byte value, long now)
        {
            if (!trigger.Enabled)
            {
                _pulled = false;
                _clickUntil = 0;
                return 0;
            }

            double strength = trigger.Strength / 100.0;
            double depth = value / 255.0;
            switch (trigger.Preset)
            {
                case 1:
                    return value >= 77 ? strength * (0.12 + 0.18 * depth) : 0;
                case 2:
                    return value >= 51 ? strength * (0.3 + 0.4 * depth) : 0;
                default:
                    bool pulled = value >= (_pulled ? 90 : 128);
                    if (pulled && !_pulled)
                        _clickUntil = now + ClickMs;
                    _pulled = pulled;
                    return now < _clickUntil ? strength : 0;
            }
        }
    }

    private readonly record struct XboxMotors(double Low, double High, double LeftTrigger, double RightTrigger);

    private sealed class XboxPad
    {
        private const int RefreshMs = 250;
        private int _slot;
        private readonly object? _gamepad;
        private XboxMotors _applied;
        private long _lastWrite;

        private XboxPad(int slot, object? gamepad)
        {
            _slot = slot;
            _gamepad = gamepad;
        }

        public static async Task<XboxPad?> OpenAsync(CancellationToken token)
        {
            int slot = FindXInputSlot();
            object? gamepad = FindGamepad();
            if (gamepad == null && slot >= 0)
            {
                await Task.Delay(250, token).ConfigureAwait(false);
                gamepad = FindGamepad();
            }
            return slot < 0 && gamepad == null ? null : new XboxPad(slot, gamepad);
        }

        public static object? FindGamepad()
        {
#if !CROSSPLAT
            if (!OperatingSystem.IsWindowsVersionAtLeast(10, 0, 10240))
                return null;
            try
            {
                var gamepads = Windows.Gaming.Input.Gamepad.Gamepads;
                return gamepads.Count > 0 ? gamepads[0] : null;
            }
            catch (Exception ex) when (ex is COMException or TypeInitializationException)
            {
                return null;
            }
#else
            return null;
#endif
        }

        public bool TryRead(out byte left, out byte right)
        {
            left = right = 0;
            if (_slot >= 0 && XInputGetState((uint)_slot, out XInputState state) == 0)
            {
                left = state.LeftTrigger;
                right = state.RightTrigger;
                return true;
            }
            _slot = FindXInputSlot();
            if (_slot >= 0)
                return true;
#if !CROSSPLAT
            if (_gamepad is Windows.Gaming.Input.Gamepad gamepad && OperatingSystem.IsWindowsVersionAtLeast(10, 0, 10240))
            {
                Windows.Gaming.Input.GamepadReading reading = gamepad.GetCurrentReading();
                left = (byte)Math.Clamp(reading.LeftTrigger * 255.0, 0, 255);
                right = (byte)Math.Clamp(reading.RightTrigger * 255.0, 0, 255);
                return true;
            }
#endif
            return false;
        }

        public void Apply(XboxMotors motors, bool force = false)
        {
            long now = Environment.TickCount64;
            bool active = motors != default;
            if (!force && motors == _applied && (!active || now - _lastWrite < RefreshMs))
                return;

            if (_slot >= 0)
            {
                XInputVibration vibration = new()
                {
                    Left = (ushort)Math.Clamp(motors.Low * 65535.0, 0, 65535),
                    Right = (ushort)Math.Clamp(motors.High * 65535.0, 0, 65535)
                };
                XInputSetState((uint)_slot, in vibration);
            }
#if !CROSSPLAT
            if (_gamepad is Windows.Gaming.Input.Gamepad gamepad && OperatingSystem.IsWindowsVersionAtLeast(10, 0, 10240))
            {
                gamepad.Vibration = new Windows.Gaming.Input.GamepadVibration
                {
                    LeftMotor = Math.Clamp(motors.Low, 0, 1),
                    RightMotor = Math.Clamp(motors.High, 0, 1),
                    LeftTrigger = Math.Clamp(motors.LeftTrigger, 0, 1),
                    RightTrigger = Math.Clamp(motors.RightTrigger, 0, 1)
                };
            }
#endif
            _applied = motors;
            _lastWrite = now;
        }

        public void Reset()
        {
            try
            {
                Apply(default, true);
            }
            catch (Exception ex) when (ex is COMException or InvalidOperationException) { }
        }
    }

    private static int FindXInputSlot()
    {
        if (!OperatingSystem.IsWindows())
            return -1;
        try
        {
            for (uint slot = 0; slot < XInputSlots; slot++)
            {
                if (XInputGetState(slot, out _) == 0)
                    return (int)slot;
            }
        }
        catch (Exception ex) when (ex is DllNotFoundException or EntryPointNotFoundException) { }
        return -1;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct XInputState
    {
        public uint PacketNumber;
        public ushort Buttons;
        public byte LeftTrigger;
        public byte RightTrigger;
        public short ThumbLX;
        public short ThumbLY;
        public short ThumbRX;
        public short ThumbRY;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct XInputVibration
    {
        public ushort Left;
        public ushort Right;
    }

    [LibraryImport("xinput1_4.dll")]
    private static partial uint XInputGetState(uint index, out XInputState state);

    [LibraryImport("xinput1_4.dll")]
    private static partial uint XInputSetState(uint index, in XInputVibration vibration);
}
