using System.Runtime.InteropServices;

namespace Voidstrap.Integrations.FrameWarp
{
    internal sealed unsafe class NativeObject(IntPtr address) : IDisposable
    {
        private IntPtr _address = address;

        public IntPtr Address => _address;

        public void* this[int slot] => (*(void***)_address)[slot];

        public NativeObject As(in Guid interfaceId)
        {
            Marshal.ThrowExceptionForHR(Marshal.QueryInterface(_address, in interfaceId, out IntPtr result));
            return new NativeObject(result);
        }

        public NativeObject Get(int slot)
        {
            IntPtr result;
            Marshal.ThrowExceptionForHR(((delegate* unmanaged[Stdcall]<IntPtr, IntPtr*, int>)this[slot])(_address, &result));
            return new NativeObject(result);
        }

        public NativeObject Get(int slot, IntPtr input)
        {
            IntPtr result;
            Marshal.ThrowExceptionForHR(((delegate* unmanaged[Stdcall]<IntPtr, IntPtr, IntPtr*, int>)this[slot])(_address, input, &result));
            return new NativeObject(result);
        }

        public int GetNumber(int slot)
        {
            int result;
            Marshal.ThrowExceptionForHR(((delegate* unmanaged[Stdcall]<IntPtr, int*, int>)this[slot])(_address, &result));
            return result;
        }

        public void Set(int slot, IntPtr value) =>
            Marshal.ThrowExceptionForHR(((delegate* unmanaged[Stdcall]<IntPtr, IntPtr, int>)this[slot])(_address, value));

        public void Set(int slot, IntPtr value, IntPtr other) =>
            Marshal.ThrowExceptionForHR(((delegate* unmanaged[Stdcall]<IntPtr, IntPtr, IntPtr, int>)this[slot])(_address, value, other));

        public void Call(int slot) => Marshal.ThrowExceptionForHR(((delegate* unmanaged[Stdcall]<IntPtr, int>)this[slot])(_address));

        public void Dispose()
        {
            if (_address != IntPtr.Zero)
                Marshal.Release(_address);
            _address = IntPtr.Zero;
        }
    }
}
