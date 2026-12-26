#if CROSSPLAT
using System;
using System.Collections.Generic;
using System.Linq;
using Silk.NET.GLFW;
using Silk.NET.Input;
using Silk.NET.Windowing;

namespace Voidstrap.UI;

internal sealed class LinuxInputPlatform(IInputPlatform inner) : IInputPlatform
{
    private static readonly string[] CallbackSetters =
    [
        "glfwSetCharCallback",
        "glfwSetKeyCallback",
        "glfwSetMouseButtonCallback",
        "glfwSetCursorEnterCallback",
        "glfwSetCursorPosCallback",
        "glfwSetScrollCallback",
    ];

    private static nint[]? _setters;

    internal static void Install()
    {
        Silk.NET.Input.Glfw.GlfwInput.RegisterPlatform();
        foreach (IInputPlatform platform in InputWindowExtensions.Platforms.ToArray())
        {
            if (platform is LinuxInputPlatform)
                continue;
            InputWindowExtensions.Remove(platform);
            InputWindowExtensions.Add(new LinuxInputPlatform(platform));
        }
    }

    public bool IsApplicable(IView view) => inner.IsApplicable(view);

    public IInputContext CreateInput(IView view) => new Context(inner.CreateInput(view));

    private static unsafe void ClearCallbacks(nint window)
    {
        if (window == 0)
            return;
        _setters ??= Array.ConvertAll(CallbackSetters, name => GlfwProvider.GLFW.Value.Context.GetProcAddress(name));
        foreach (nint setter in _setters)
            _ = ((delegate* unmanaged[Cdecl]<nint, nint, nint>)setter)(window, 0);
    }

    private sealed class Context(IInputContext inner) : IInputContext
    {
        private bool _disposed;

        public nint Handle => inner.Handle;

        public IReadOnlyList<IGamepad> Gamepads => inner.Gamepads;

        public IReadOnlyList<IJoystick> Joysticks => inner.Joysticks;

        public IReadOnlyList<IKeyboard> Keyboards => inner.Keyboards;

        public IReadOnlyList<IMouse> Mice => inner.Mice;

        public IReadOnlyList<IInputDevice> OtherDevices => inner.OtherDevices;

        public event Action<IInputDevice, bool>? ConnectionChanged
        {
            add => inner.ConnectionChanged += value;
            remove => inner.ConnectionChanged -= value;
        }

        public void Dispose()
        {
            if (_disposed)
                return;
            _disposed = true;
            ClearCallbacks(inner.Handle);
            inner.Dispose();
        }
    }
}
#endif
