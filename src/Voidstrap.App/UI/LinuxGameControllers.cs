#if CROSSPLAT
using System;
using System.Reflection;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using Silk.NET.Core.Contexts;
using Silk.NET.GLFW;

namespace Voidstrap.UI;

// The window library looks for game controllers when the first window opens. For that it opens and closes every input
// device of the PC, which held up each start for a quarter of a second, and no part of Voidstrap uses what it finds.
internal static unsafe class LinuxGameControllers
{
    private const string LogIdent = "LinuxGameControllers";

    internal static void SkipSearch()
    {
        try
        {
            object functions = GlfwProvider.UninitializedGLFW.Value.CurrentVTable;
            FieldInfo? source = functions.GetType().GetField("_ctx", BindingFlags.Instance | BindingFlags.NonPublic);
            if (source?.GetValue(functions) is INativeContext library)
                source.SetValue(functions, new WithoutControllers(library));
            else
                App.Logger.WriteWarning(LogIdent, "The window library still looks for game controllers");
        }
        catch (Exception ex)
        {
            App.Logger.WriteWarning(LogIdent, "The window library still looks for game controllers: " + ex.GetBaseException().Message);
        }
    }

    // The library gives the same answers for a controller that is not connected
    private static nint AnswerFor(string function) =>
        function switch
        {
            "glfwJoystickPresent" or "glfwJoystickIsGamepad" or "glfwGetJoystickName" or "glfwGetGamepadName" =>
                (nint)(delegate* unmanaged[Cdecl]<int, nint>)&NotConnected,
            "glfwGetJoystickAxes" or "glfwGetJoystickButtons" or "glfwGetJoystickHats" =>
                (nint)(delegate* unmanaged[Cdecl]<int, int*, nint>)&NoValues,
            "glfwGetGamepadState" => (nint)(delegate* unmanaged[Cdecl]<int, GamepadState*, int>)&NoState,
            _ => 0,
        };

    [UnmanagedCallersOnly(CallConvs = [typeof(CallConvCdecl)])]
    private static nint NotConnected(int controller) => 0;

    [UnmanagedCallersOnly(CallConvs = [typeof(CallConvCdecl)])]
    private static nint NoValues(int controller, int* count)
    {
        *count = 0;
        return 0;
    }

    [UnmanagedCallersOnly(CallConvs = [typeof(CallConvCdecl)])]
    private static int NoState(int controller, GamepadState* state)
    {
        *state = default;
        return 0;
    }

    private sealed class WithoutControllers(INativeContext library) : INativeContext
    {
        public nint GetProcAddress(string proc, int? slot = null)
        {
            nint answer = AnswerFor(proc);
            return answer != 0 ? answer : library.GetProcAddress(proc, slot);
        }

        public bool TryGetProcAddress(string proc, out nint addr, int? slot = null)
        {
            addr = AnswerFor(proc);
            return addr != 0 || library.TryGetProcAddress(proc, out addr, slot);
        }

        public void Dispose() => library.Dispose();
    }
}
#endif
