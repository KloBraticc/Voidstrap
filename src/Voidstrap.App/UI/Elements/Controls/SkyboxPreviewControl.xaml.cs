using System.Numerics;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using Voidstrap.Utility;

namespace Voidstrap.UI.Elements.Controls;

public partial class SkyboxPreviewControl : UserControl
{
    private const int FrameLimit = 1600;

    private const float FieldOfView = 100f;

    private const float StartPitch = 12f;

    private const float PitchLimit = 88f;

    private static readonly (Vector3 Major, Vector3 Right, Vector3 Up)[] FaceAxes =
    [
        (new(0, 0, 1), new(-1, 0, 0), new(0, 1, 0)),
        (new(0, -1, 0), new(0, 0, -1), new(-1, 0, 0)),
        (new(0, 0, -1), new(1, 0, 0), new(0, 1, 0)),
        (new(1, 0, 0), new(0, 0, 1), new(0, 1, 0)),
        (new(-1, 0, 0), new(0, 0, -1), new(0, 1, 0)),
        (new(0, 1, 0), new(0, 0, -1), new(1, 0, 0)),
    ];

    public static readonly DependencyProperty PackNameProperty = DependencyProperty.Register(
        nameof(PackName),
        typeof(string),
        typeof(SkyboxPreviewControl),
        new PropertyMetadata(null, OnSourceChanged)
    );

    public static readonly DependencyProperty ReloadKeyProperty = DependencyProperty.Register(
        nameof(ReloadKey),
        typeof(int),
        typeof(SkyboxPreviewControl),
        new PropertyMetadata(0, OnSourceChanged)
    );

    private Raster[] _faces = [];

    private WriteableBitmap? _bitmap;

    private int[] _frame = [];

    private CancellationTokenSource? _loadCts;

    private float _yaw;

    private float _pitch = StartPitch;

    private Point _lastMouse;

    private bool _renderPending;

    public SkyboxPreviewControl()
    {
        InitializeComponent();
    }

    public string? PackName
    {
        get => (string?)GetValue(PackNameProperty);
        set => SetValue(PackNameProperty, value);
    }

    public int ReloadKey
    {
        get => (int)GetValue(ReloadKeyProperty);
        set => SetValue(ReloadKeyProperty, value);
    }

    private static void OnSourceChanged(DependencyObject sender, DependencyPropertyChangedEventArgs e)
    {
        SkyboxPreviewControl control = (SkyboxPreviewControl)sender;
        if (control.IsLoaded)
            _ = control.ReloadAsync();
    }

    private void OnLoaded(object sender, RoutedEventArgs e)
    {
        _ = ReloadAsync();
    }

    private void OnUnloaded(object sender, RoutedEventArgs e)
    {
        CancelLoad();
        Clear();
    }

    private void OnSizeChanged(object sender, SizeChangedEventArgs e)
    {
        ViewClip.Rect = new Rect(e.NewSize);
        RequestRender();
    }

    private void CancelLoad()
    {
        _loadCts?.Cancel();
        _loadCts?.Dispose();
        _loadCts = null;
    }

    private void Clear()
    {
        _faces = [];
        _bitmap = null;
        _frame = [];
        View.Source = null;
    }

    private async Task ReloadAsync()
    {
        const string LOG_IDENT = "SkyboxPreviewControl::Reload";

        CancelLoad();
        string? name = PackName;
        StatusText.Visibility = Visibility.Collapsed;
        LoadingRing.Visibility = string.IsNullOrEmpty(name) ? Visibility.Collapsed : Visibility.Visible;
        if (string.IsNullOrEmpty(name))
        {
            Clear();
            return;
        }
        _loadCts = new CancellationTokenSource();
        CancellationToken token = _loadCts.Token;
        try
        {
            Raster[] faces = await Task.Run(() => SkyboxPreviewLoader.LoadAsync(name, token), token);
            if (token.IsCancellationRequested)
                return;
            _faces = faces;
            LoadingRing.Visibility = Visibility.Collapsed;
            RequestRender();
        }
        catch (Exception ex)
        {
            if (token.IsCancellationRequested)
                return;
            App.Logger.WriteWarning(LOG_IDENT, "The skybox preview could not be loaded: " + ex.Message);
            Clear();
            LoadingRing.Visibility = Visibility.Collapsed;
            StatusText.Text = Strings.Ui_Mods_SkyboxPreviewFailed;
            StatusText.Visibility = Visibility.Visible;
        }
    }

    private void RequestRender()
    {
        if (_renderPending || _faces.Length == 0)
            return;
        _renderPending = true;
        Dispatcher.BeginInvoke(DispatcherPriority.Render, RenderFrame);
    }

    private void RenderFrame()
    {
        _renderPending = false;
        DpiScale dpi = VisualTreeHelper.GetDpi(this);
        int width = Math.Min(FrameLimit, (int)Math.Ceiling(ActualWidth * dpi.DpiScaleX));
        int height = Math.Min(FrameLimit, (int)Math.Ceiling(ActualHeight * dpi.DpiScaleY));
        if (_faces.Length == 0 || width <= 0 || height <= 0)
            return;
        if (_bitmap == null || _bitmap.PixelWidth != width || _bitmap.PixelHeight != height)
        {
            _bitmap = new WriteableBitmap(width, height, 96, 96, PixelFormats.Bgr32, null);
            _frame = new int[width * height];
            View.Source = _bitmap;
        }
        (float yawSin, float yawCos) = MathF.SinCos(float.DegreesToRadians(_yaw));
        (float pitchSin, float pitchCos) = MathF.SinCos(float.DegreesToRadians(_pitch));
        Vector3 forward = new(yawSin * pitchCos, pitchSin, -yawCos * pitchCos);
        Vector3 right = new(yawCos, 0, yawSin);
        Vector3 up = Vector3.Cross(right, forward);
        float step = 2f * MathF.Tan(float.DegreesToRadians(FieldOfView / 2f)) / width;
        Raster[] faces = _faces;
        int[] frame = _frame;
        Parallel.For(
            0,
            height,
            y =>
            {
                Vector3 row = forward + up * ((height / 2f - y - 0.5f) * step);
                for (int x = 0; x < width; x++)
                    frame[y * width + x] = Sample(faces, row + right * ((x + 0.5f - width / 2f) * step));
            }
        );
        _bitmap.WritePixels(new Int32Rect(0, 0, width, height), frame, width * 4, 0);
    }

    private static int Sample(Raster[] faces, Vector3 direction)
    {
        Vector3 size = Vector3.Abs(direction);
        int index =
            size.Y >= size.X && size.Y >= size.Z ? (direction.Y > 0 ? 5 : 1)
            : size.X >= size.Z ? (direction.X > 0 ? 3 : 4)
            : direction.Z > 0 ? 0
            : 2;
        (Vector3 major, Vector3 right, Vector3 up) = FaceAxes[index];
        Raster face = faces[index];
        float depth = Vector3.Dot(direction, major);
        float x = Math.Clamp((Vector3.Dot(direction, right) / depth + 1f) * 0.5f * face.Width - 0.5f, 0f, face.Width - 1f);
        float y = Math.Clamp((1f - Vector3.Dot(direction, up) / depth) * 0.5f * face.Height - 0.5f, 0f, face.Height - 1f);
        int left = (int)x;
        int top = (int)y;
        int next = left + 1 < face.Width ? 4 : 0;
        int below = top + 1 < face.Height ? face.Width * 4 : 0;
        int offset = (top * face.Width + left) * 4;
        byte[] pixels = face.Pixels;
        return Channel(0) | Channel(1) << 8 | Channel(2) << 16;

        int Channel(int channel)
        {
            int start = offset + channel;
            float upper = float.Lerp(pixels[start], pixels[start + next], x - left);
            float lower = float.Lerp(pixels[start + below], pixels[start + below + next], x - left);
            return (int)(float.Lerp(upper, lower, y - top) + 0.5f);
        }
    }

    private void OnDragStarted(object sender, MouseButtonEventArgs e)
    {
        _lastMouse = e.GetPosition(this);
        CaptureMouse();
        e.Handled = true;
    }

    private void OnDragMoved(object sender, MouseEventArgs e)
    {
        if (!IsMouseCaptured || ActualWidth <= 0)
            return;
        Point position = e.GetPosition(this);
        float degreesPerPixel = FieldOfView / (float)ActualWidth;
        _yaw = (_yaw - (float)(position.X - _lastMouse.X) * degreesPerPixel) % 360f;
        _pitch = Math.Clamp(_pitch + (float)(position.Y - _lastMouse.Y) * degreesPerPixel, -PitchLimit, PitchLimit);
        _lastMouse = position;
        RequestRender();
    }

    private void OnDragEnded(object sender, MouseButtonEventArgs e)
    {
        ReleaseMouseCapture();
    }
}
