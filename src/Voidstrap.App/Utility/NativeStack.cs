#if !CROSSPLAT
using System.Runtime.InteropServices;

namespace Voidstrap.Utility;

internal static unsafe partial class NativeStack
{
    private const int MaxFrames = 80;

    private const int ContextSize = 1232;

    private const int StackFrameSize = 512;

    private const int SymbolNameLength = 256;

    private const uint ContextFull = 0x10000B;

    private const uint ThreadAccess = 0x0002 | 0x0008 | 0x0040;

    private const uint MachineAmd64 = 0x8664;

    private static readonly object Gate = new();

    private static uint _threadId;

    private static bool _symbolsReady;

    public static void RememberCurrentThread()
    {
        _threadId = GetCurrentThreadId();
        _ = Task.Run(static () => Marshal.PrelinkAll(typeof(NativeStack)));
    }

    public static ulong[] Capture()
    {
        if (_threadId == 0 || RuntimeInformation.ProcessArchitecture != Architecture.X64)
            return [];
        lock (Gate)
        {
            nint thread = OpenThread(ThreadAccess, 0, _threadId);
            if (thread == 0)
                return [];
            void* context = NativeMemory.AlignedAlloc(ContextSize, 16);
            byte* frame = stackalloc byte[StackFrameSize];
            ulong* addresses = stackalloc ulong[MaxFrames];
            try
            {
                NativeMemory.Clear(context, ContextSize);
                *(uint*)((byte*)context + 0x30) = ContextFull;
                if (SuspendThread(thread) == uint.MaxValue)
                    return [];
                int captured = GetThreadContext(thread, context);
                ResumeThread(thread);
                if (captured == 0)
                    return [];
                NativeMemory.Clear(frame, StackFrameSize);
                SetAddress(frame, 0, *(ulong*)((byte*)context + 0xF8));
                SetAddress(frame, 32, *(ulong*)((byte*)context + 0xA0));
                SetAddress(frame, 48, *(ulong*)((byte*)context + 0x98));
                int count = 0;
                while (
                    count < MaxFrames
                    && StackWalk64(MachineAmd64, GetCurrentProcess(), thread, frame, context, 0, &FindFunction, &FindModule, 0) != 0
                    && *(ulong*)frame != 0
                )
                    addresses[count++] = *(ulong*)frame;
                return new ReadOnlySpan<ulong>(addresses, count).ToArray();
            }
            finally
            {
                NativeMemory.AlignedFree(context);
                CloseHandle(thread);
            }
        }
    }

    public static string Describe(ulong[] addresses, Func<ulong, string?>? managedName)
    {
        if (addresses.Length == 0)
            return "";
        lock (Gate)
        {
            nint process = GetCurrentProcess();
            if (_symbolsReady)
            {
                SymRefreshModuleList(process);
            }
            else
            {
                SymSetOptions(0x2 | 0x4);
                _symbolsReady = SymInitializeW(process, null, 1) != 0;
            }
            System.Text.StringBuilder builder = new("\n  UI thread stack at the freeze:");
            foreach (ulong address in addresses)
                builder.Append("\n    at ").Append(managedName?.Invoke(address) ?? Describe(process, address));
            return builder.ToString();
        }
    }

    [UnmanagedCallersOnly]
    private static nint FindFunction(nint process, ulong address) => RtlLookupFunctionEntry(address, out _, 0);

    [UnmanagedCallersOnly]
    private static ulong FindModule(nint process, ulong address)
    {
        RtlLookupFunctionEntry(address, out ulong module, 0);
        return module != 0 ? module : (ulong)RtlPcToFileHeader(address, out _);
    }

    private static void SetAddress(byte* frame, int offset, ulong value)
    {
        *(ulong*)(frame + offset) = value;
        *(uint*)(frame + offset + 12) = 3;
    }

    private static string Describe(nint process, ulong address)
    {
        string module = "?";
        char* path = stackalloc char[260];
        if (GetModuleHandleExW(0x4 | 0x2, (nint)address, out nint handle) != 0)
        {
            uint length = GetModuleFileNameW(handle, path, 260);
            if (length > 0)
                module = Path.GetFileName(new string(path, 0, (int)length));
        }
        else
            return module + "+0x" + address.ToString("X");
        int bufferSize = 88 + SymbolNameLength * 2;
        byte* symbol = stackalloc byte[bufferSize];
        NativeMemory.Clear(symbol, (nuint)bufferSize);
        *(uint*)symbol = 88;
        *(uint*)(symbol + 80) = SymbolNameLength;
        if (SymFromAddrW(process, address, out ulong displacement, symbol) != 0)
        {
            int nameLength = (int)Math.Min(*(uint*)(symbol + 76), SymbolNameLength);
            return module + "!" + new string((char*)(symbol + 84), 0, nameLength) + "+0x" + displacement.ToString("X");
        }
        return module + "+0x" + (address - (ulong)handle).ToString("X");
    }

    [LibraryImport("kernel32.dll")]
    private static partial uint GetCurrentThreadId();

    [LibraryImport("kernel32.dll")]
    private static partial nint GetCurrentProcess();

    [LibraryImport("kernel32.dll", SetLastError = true)]
    private static partial nint OpenThread(uint access, int inherit, uint threadId);

    [LibraryImport("kernel32.dll", SetLastError = true)]
    private static partial uint SuspendThread(nint thread);

    [LibraryImport("kernel32.dll")]
    private static partial uint ResumeThread(nint thread);

    [LibraryImport("kernel32.dll", SetLastError = true)]
    private static partial int GetThreadContext(nint thread, void* context);

    [LibraryImport("kernel32.dll")]
    private static partial int CloseHandle(nint handle);

    [LibraryImport("kernel32.dll", EntryPoint = "GetModuleHandleExW")]
    private static partial int GetModuleHandleExW(uint flags, nint address, out nint module);

    [LibraryImport("kernel32.dll", EntryPoint = "GetModuleFileNameW")]
    private static partial uint GetModuleFileNameW(nint module, char* path, uint size);

    [LibraryImport("kernel32.dll")]
    private static partial nint RtlLookupFunctionEntry(ulong address, out ulong imageBase, nint historyTable);

    [LibraryImport("kernel32.dll")]
    private static partial nint RtlPcToFileHeader(ulong address, out nint imageBase);

    [LibraryImport("dbghelp.dll")]
    private static partial uint SymSetOptions(uint options);

    [LibraryImport("dbghelp.dll", EntryPoint = "SymInitializeW", StringMarshalling = StringMarshalling.Utf16)]
    private static partial int SymInitializeW(nint process, string? searchPath, int invade);

    [LibraryImport("dbghelp.dll")]
    private static partial int SymRefreshModuleList(nint process);

    [LibraryImport("dbghelp.dll", EntryPoint = "SymFromAddrW")]
    private static partial int SymFromAddrW(nint process, ulong address, out ulong displacement, byte* symbol);

    [LibraryImport("dbghelp.dll")]
    private static partial int StackWalk64(
        uint machine,
        nint process,
        nint thread,
        byte* frame,
        void* context,
        nint readMemory,
        delegate* unmanaged<nint, ulong, nint> functionTableAccess,
        delegate* unmanaged<nint, ulong, ulong> getModuleBase,
        nint translateAddress
    );
}
#endif
