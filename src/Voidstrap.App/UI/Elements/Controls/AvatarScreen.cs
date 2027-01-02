using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;

namespace Voidstrap.UI.Elements.Controls;

internal sealed unsafe class AvatarScreen
{
    private readonly Dispatcher _dispatcher;

    private readonly DispatcherPriority _priority;

    private readonly DrawingVisual _visual;

    private readonly Action<uint> _shown;

    private readonly Action<string> _failed;

    private readonly Action _present;

    private readonly AvatarStageHandle _stage;

    private WriteableBitmap? _bitmap;

    private Size _area;

    private bool _stopped;

    public AvatarScreen(Dispatcher dispatcher, DispatcherPriority priority, DrawingVisual visual, bool everyFrame, Action<uint> shown, Action<string> failed)
    {
        _dispatcher = dispatcher;
        _priority = priority;
        _visual = visual;
        _shown = shown;
        _failed = failed;
        _present = Present;
        GCHandle self = GCHandle.Alloc(this);
        NativeAvatar.Listener listener = new() { Context = GCHandle.ToIntPtr(self), Ready = &OnReady, Failed = &OnFailed, Closed = &OnClosed };
        _stage = NativeAvatar.CreateStage(listener, everyFrame);
        if (!_stage.IsInvalid)
            return;
        self.Free();
        throw new InvalidOperationException("the drawing thread could not be started");
    }

    public AvatarStageHandle Stage => _stage;

    public void Resize(Size area, int width, int height)
    {
        NativeAvatar.Resize(_stage, width, height);
        _dispatcher.BeginInvoke(() => Place(area));
    }

    public void Stop()
    {
        _stopped = true;
        _bitmap = null;
        _stage.Dispose();
    }

    private void Place(Size area)
    {
        if (_stopped || area == _area)
            return;
        _area = area;
        Draw();
    }

    private void Draw()
    {
        if (_bitmap == null)
            return;
        using DrawingContext context = _visual.RenderOpen();
        context.DrawImage(_bitmap, new Rect(_area));
    }

    private void Present()
    {
        if (_stopped || !NativeAvatar.TakeFrame(_stage, out NativeAvatar.Frame frame))
            return;
        try
        {
            bool fresh = _bitmap == null || _bitmap.PixelWidth != frame.Width || _bitmap.PixelHeight != frame.Height;
            if (_bitmap == null || fresh)
                _bitmap = new WriteableBitmap(frame.Width, frame.Height, 96.0, 96.0, PixelFormats.Pbgra32, null);
            _bitmap.WritePixels(new Int32Rect(0, 0, frame.Width, frame.Height), frame.Pixels, frame.Width * frame.Height * 4, frame.Width * 4);
            if (fresh)
                Draw();
            _shown(frame.Scene);
        }
        catch (Exception ex)
        {
            _stopped = true;
            _failed(ex.Message);
        }
        finally
        {
            NativeAvatar.GiveFrameBack(_stage);
        }
    }

    private static AvatarScreen Find(nint context) => (AvatarScreen)GCHandle.FromIntPtr(context).Target!;

    [UnmanagedCallersOnly(CallConvs = [typeof(CallConvCdecl)])]
    private static void OnReady(nint context)
    {
        AvatarScreen screen = Find(context);
        screen._dispatcher.BeginInvoke(screen._priority, screen._present);
    }

    [UnmanagedCallersOnly(CallConvs = [typeof(CallConvCdecl)])]
    private static void OnFailed(nint context, byte* text, nuint length) => Find(context)._failed(NativeAvatar.ReadText(text, length));

    [UnmanagedCallersOnly(CallConvs = [typeof(CallConvCdecl)])]
    private static void OnClosed(nint context) => GCHandle.FromIntPtr(context).Free();
}
