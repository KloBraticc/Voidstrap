using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Media.Media3D;
using System.Windows.Threading;
using Voidstrap.Integrations.FastFlagPreview;
using Voidstrap.Models;
using Voidstrap.Resources;

namespace Voidstrap.UI.Elements.Controls
{
    public partial class FastFlagPreviewControl : UserControl
    {
        private static readonly bool Supports3D = Voidstrap.Utility.Platform.IsWindows;

        private static readonly Point3D Target = new(0, 6, 0);

        private const double OrbitRadius = 70;

        private const double OrbitHeight = 22;

        private const int SoftwareFrameLimit = 640;

        private readonly DispatcherTimer _settingsTimer = new() { Interval = TimeSpan.FromMilliseconds(800) };

        private readonly DispatcherTimer _frameTimer = new(DispatcherPriority.Render) { Interval = TimeSpan.FromMilliseconds(33) };

        private readonly AvatarSoftwareRenderer? _renderer = Supports3D ? null : new AvatarSoftwareRenderer();

        private readonly List<PreviewPart> _grass = new();

        private readonly List<double> _grassPhase = new();

        private FastFlagPreviewSettings? _settings;

        private Color _skyColor;

        private double _angle = 0.6;

        private DateTime _lastFrame = DateTime.UtcNow;

        private double _time;

        private MeshGeometry3D? _grassMesh;

        private CancellationTokenSource? _softwareCancellation;

        private bool _softwareBusy;

        private WriteableBitmap? _softwareBitmap;

        public FastFlagPreviewControl()
        {
            InitializeComponent();
            if (!Supports3D)
            {
                Host.Children.Remove(Viewport);
                SoftwareView.Visibility = Visibility.Visible;
            }
        }

        private void OnLoaded(object sender, RoutedEventArgs e)
        {
            _settingsTimer.Tick += OnSettingsTick;
            _settingsTimer.Start();
            if (Supports3D)
            {
                _frameTimer.Tick += OnFrameTick;
                _frameTimer.Start();
            }
            else
            {
                _softwareCancellation = new CancellationTokenSource();
            }
            _lastFrame = DateTime.UtcNow;
            RealisticToggle.IsChecked = RustudioRenderer.IsSupported && App.Settings.Prop.FastFlagPreviewRealistic;
            RealisticToggle.Visibility = RustudioRenderer.IsSupported ? Visibility.Visible : Visibility.Collapsed;
            Refresh(true);
        }

        private void OnUnloaded(object sender, RoutedEventArgs e)
        {
            _settingsTimer.Stop();
            _settingsTimer.Tick -= OnSettingsTick;
            _frameTimer.Stop();
            _frameTimer.Tick -= OnFrameTick;
            _softwareCancellation?.Cancel();
            _softwareCancellation?.Dispose();
            _softwareCancellation = null;
            CancelRealistic();
        }

        private void OnSizeChanged(object sender, SizeChangedEventArgs e)
        {
            if (!Supports3D)
                RenderSoftware();
        }

        private void OnSettingsTick(object? sender, EventArgs e) => Refresh(false);

        private void Refresh(bool force)
        {
            FastFlagPreviewSettings settings = FastFlagPreviewReader.Read();
            if (!force && _settings?.Signature == settings.Signature)
                return;
            _settings = settings;
            BuildScene(settings);
            StartRealistic();
        }

        private CancellationTokenSource? _realisticCancellation;

        private void OnRealisticChanged(object sender, RoutedEventArgs e)
        {
            bool enabled = RealisticToggle.IsChecked == true;
            if (App.Settings.Prop.FastFlagPreviewRealistic != enabled)
            {
                App.Settings.Prop.FastFlagPreviewRealistic = enabled;
                App.Settings.Save();
            }
            StartRealistic();
        }

        private void CancelRealistic()
        {
            _realisticCancellation?.Cancel();
            _realisticCancellation?.Dispose();
            _realisticCancellation = null;
        }

        private async void StartRealistic()
        {
            const string LOG_IDENT = "FastFlagPreviewControl::StartRealistic";
            CancelRealistic();
            if (!IsLoaded || _settings is not FastFlagPreviewSettings settings || RealisticToggle.IsChecked != true || !RustudioRenderer.IsSupported)
            {
                RealisticView.Visibility = Visibility.Collapsed;
                RealisticStatus.Visibility = Visibility.Collapsed;
                return;
            }
            CancellationTokenSource cancellation = new();
            _realisticCancellation = cancellation;
            RealisticStatus.Text = Strings.Ui_FastFlags_Preview_Rendering;
            RealisticStatus.Visibility = Visibility.Visible;
            double scale = VisualTreeHelper.GetDpi(this).DpiScaleX;
            int width = (int)Math.Max(160, ActualWidth * scale);
            int height = (int)Math.Max(120, ActualHeight * scale);
            try
            {
                BitmapSource image = await Task.Run(() => RustudioRenderer.RenderAsync(settings, width, height, cancellation.Token));
                if (cancellation.IsCancellationRequested)
                    return;
                RealisticView.Source = image;
                RealisticView.Visibility = Visibility.Visible;
                RealisticStatus.Visibility = Visibility.Collapsed;
            }
            catch (OperationCanceledException)
            {
            }
            catch (Exception ex)
            {
                App.Logger.WriteException(LOG_IDENT, ex);
                if (cancellation.IsCancellationRequested)
                    return;
                RealisticView.Visibility = Visibility.Collapsed;
                RealisticStatus.Text = Strings.Ui_FastFlags_Preview_Failed;
            }
        }

        private static double ViewDistance(FastFlagPreviewSettings settings) => 60 + (settings.Quality - 1) * 24;

        private void BuildScene(FastFlagPreviewSettings settings)
        {
            _skyColor = settings.GraySky ? Color.FromRgb(150, 150, 150) : Color.FromRgb(126, 178, 230);
            Sky.Background = settings.GraySky
                ? new SolidColorBrush(_skyColor)
                : new LinearGradientBrush(Color.FromRgb(74, 136, 214), _skyColor, 90);
            double view = ViewDistance(settings);
            bool flat = settings.Quality <= 4;
            Sun.Color = flat ? Colors.Black : Scale(Color.FromRgb(184, 180, 172), 0.35 + 0.65 * settings.ShadowIntensity);
            Ambient.Color = flat ? Color.FromRgb(200, 200, 204) : Color.FromRgb(122, 122, 128);
            if (Supports3D)
                RenderOptions.SetEdgeMode(Viewport, settings.MsaaSamples <= 1 ? EdgeMode.Aliased : EdgeMode.Unspecified);
            Summary.Text = string.Format(Strings.Ui_FastFlags_Preview_Summary, settings.Quality, (int)view);

            Dictionary<Color, MeshGeometry3D> batches = new();
            MeshGeometry3D ground = new();
            _grass.Clear();
            _grassPhase.Clear();
            Random random = new(11);
            foreach (PreviewPart part in PreviewPlace.Parts)
            {
                if (part.Name == "Grass")
                {
                    _grass.Add(part);
                    _grassPhase.Add(random.NextDouble() * Math.PI * 2);
                    continue;
                }
                Point3D center = part.Transform.Transform(new Point3D());
                double distance = new Vector3D(center.X, 0, center.Z).Length;
                bool baseplate = part.Size.X > 200;
                if (!baseplate && distance > view)
                    continue;
                Color color = Fog(part.Color, distance, view);
                if (part.Name is "Baseplate" or "Ground")
                {
                    AddBox(ground, part.Transform, part.Size, part.Name == "Baseplate" ? 4 : 2);
                    continue;
                }
                Color key = Quantize(color);
                if (!batches.TryGetValue(key, out MeshGeometry3D? mesh))
                    batches[key] = mesh = new MeshGeometry3D();
                int segments = Segments(settings, distance);
                switch (part.Kind)
                {
                    case PreviewPartKind.Ball:
                        AddSphere(mesh, part.Transform, part.Size, segments);
                        break;
                    case PreviewPartKind.Cylinder:
                        AddCylinder(mesh, part.Transform, part.Size, segments);
                        break;
                    case PreviewPartKind.Wedge:
                        AddWedge(mesh, part.Transform, part.Size);
                        break;
                    default:
                        AddBox(mesh, part.Transform, part.Size, 0);
                        break;
                }
            }

            Model3DGroup group = new();
            group.Children.Add(new GeometryModel3D(ground, new DiffuseMaterial(StudBrush(settings.TextureLevel))));
            foreach ((Color color, MeshGeometry3D mesh) in batches)
            {
                mesh.Freeze();
                DiffuseMaterial material = new(new SolidColorBrush(color));
                group.Children.Add(new GeometryModel3D(mesh, material) { BackMaterial = material });
            }
            _grassMesh = null;
            if (Supports3D)
            {
                SceneVisual.Content = group;
                UpdateCamera();
                UpdateGrass();
            }
            else
            {
                _staticScene = group;
                RenderSoftware();
            }
        }

        private Model3DGroup? _staticScene;

        private static int Segments(FastFlagPreviewSettings settings, double distance)
        {
            int band = distance < 60 ? 0 : distance < 150 ? 1 : distance < 300 ? 2 : 3;
            if (settings.LowPolyMeshes)
                return 6;
            if (settings.MeshLod is int[] lod)
                return lod[band] switch { 0 => 5, 1 => 8, 2 => 14, _ => 24 };
            return band switch { 0 => 24, 1 => 16, 2 => 12, _ => 8 };
        }

        private Color Fog(Color color, double distance, double view)
        {
            double start = view * 0.55;
            double amount = distance <= start ? 0 : Math.Min(1, (distance - start) / Math.Max(1, view - start)) * 0.85;
            return Color.FromRgb(
                (byte)(color.R + (_skyColor.R - color.R) * amount),
                (byte)(color.G + (_skyColor.G - color.G) * amount),
                (byte)(color.B + (_skyColor.B - color.B) * amount));
        }

        private static Color Quantize(Color color) => Color.FromRgb((byte)(color.R & 0xF8), (byte)(color.G & 0xF8), (byte)(color.B & 0xF8));

        private static Color Scale(Color color, double factor) =>
            Color.FromRgb((byte)(color.R * factor), (byte)(color.G * factor), (byte)(color.B * factor));

        private static Brush StudBrush(int level)
        {
            int size = level switch { 0 => 4, 1 => 8, 2 => 16, _ => 32 };
            WriteableBitmap bitmap = new(size, size, 96, 96, PixelFormats.Bgra32, null);
            int[] pixels = new int[size * size];
            double radius = size * 0.32;
            for (int y = 0; y < size; y++)
            {
                for (int x = 0; x < size; x++)
                {
                    double dx = x + 0.5 - size / 2.0;
                    double dy = y + 0.5 - size / 2.0;
                    double d = Math.Sqrt(dx * dx + dy * dy);
                    int shade = d < radius ? (dy < 0 ? 128 : 92) : 104;
                    if (Math.Abs(d - radius) < 0.8 && size >= 16)
                        shade = 80;
                    pixels[y * size + x] = unchecked((int)0xFF000000) | (shade << 16) | (shade << 8) | shade;
                }
            }
            bitmap.WritePixels(new Int32Rect(0, 0, size, size), pixels, size * 4, 0);
            bitmap.Freeze();
            ImageBrush brush = new(bitmap) { TileMode = TileMode.Tile, ViewportUnits = BrushMappingMode.Absolute, Viewport = new Rect(0, 0, 1, 1) };
            RenderOptions.SetBitmapScalingMode(brush, level <= 1 ? BitmapScalingMode.NearestNeighbor : BitmapScalingMode.HighQuality);
            brush.Freeze();
            return brush;
        }

        private void OnFrameTick(object? sender, EventArgs e)
        {
            DateTime now = DateTime.UtcNow;
            double delta = Math.Min(0.1, (now - _lastFrame).TotalSeconds);
            _lastFrame = now;
            _time += delta;
            _angle += delta * 0.12;
            UpdateCamera();
            UpdateGrass();
        }

        private Point3D CameraPosition() => new(Math.Cos(_angle) * OrbitRadius, OrbitHeight, Math.Sin(_angle) * OrbitRadius);

        private void UpdateCamera()
        {
            Point3D position = CameraPosition();
            Camera.Position = position;
            Camera.LookDirection = Target - position;
        }

        private void UpdateGrass()
        {
            if (_settings is not FastFlagPreviewSettings settings)
                return;
            double amplitude = settings.GrassMovement switch { 0 => 0, 1 => 0.08, 2 => 0.18, 3 => 0.32, 4 => 0.5, _ => 0.22 };
            Point3D camera = CameraPosition();
            double view = ViewDistance(settings);
            Point3DCollection positions = new(_grass.Count * 3);
            Int32Collection indices = new(_grass.Count * 6);
            List<Color> colors = new();
            for (int i = 0; i < _grass.Count; i++)
            {
                PreviewPart blade = _grass[i];
                Point3D center = blade.Transform.Transform(new Point3D());
                double distance = (new Point3D(center.X, camera.Y * 0.2, center.Z) - camera).Length;
                if (settings.MaxGrassDistance <= 0 || distance >= settings.MaxGrassDistance || distance > view)
                    continue;
                double scale = distance <= settings.MinGrassDistance
                    ? 1
                    : 1 - (distance - settings.MinGrassDistance) / Math.Max(1, settings.MaxGrassDistance - settings.MinGrassDistance);
                double height = blade.Size.Y * scale;
                if (height < 0.05)
                    continue;
                Vector3D side = blade.Transform.Transform(new Vector3D(0, 0, blade.Size.Z / 2));
                double sway = amplitude * height * Math.Sin(_time * 2.2 + _grassPhase[i]);
                Point3D foot = new(center.X, 0.1, center.Z);
                int start = positions.Count;
                positions.Add(foot + side);
                positions.Add(foot - side);
                positions.Add(new Point3D(center.X + sway, 0.1 + height, center.Z + sway * 0.6));
                indices.Add(start);
                indices.Add(start + 1);
                indices.Add(start + 2);
                indices.Add(start + 1);
                indices.Add(start);
                indices.Add(start + 2);
            }
            MeshGeometry3D mesh = new() { Positions = positions, TriangleIndices = indices };
            mesh.Freeze();
            _grassMesh = mesh;
            DiffuseMaterial material = new(new SolidColorBrush(Color.FromRgb(72, 152, 66)));
            GeometryModel3D model = new(mesh, material) { BackMaterial = material };
            if (Supports3D)
                GrassVisual.Content = model;
        }

        private async void RenderSoftware()
        {
            const string LOG_IDENT = "FastFlagPreviewControl::RenderSoftware";
            if (_renderer == null || _softwareBusy || _softwareCancellation == null || _staticScene == null || !IsLoaded)
                return;
            CancellationToken token = _softwareCancellation.Token;
            _softwareBusy = true;
            try
            {
                UpdateGrass();
                Model3DGroup scene = new();
                scene.Children.Add(_staticScene);
                if (_grassMesh != null)
                    scene.Children.Add(new GeometryModel3D(_grassMesh, new DiffuseMaterial(new SolidColorBrush(Color.FromRgb(72, 152, 66)))));
                _renderer.SetAvatar(scene);
                DpiScale dpi = VisualTreeHelper.GetDpi(this);
                int width = Math.Min(SoftwareFrameLimit, (int)Math.Ceiling(ActualWidth * dpi.DpiScaleX));
                int height = Math.Min(SoftwareFrameLimit, (int)Math.Ceiling(ActualHeight * dpi.DpiScaleY));
                if (width <= 0 || height <= 0)
                    return;
                Point3D position = CameraPosition();
                int[] frame = new int[width * height];
                Action<int[], CancellationToken> render = _renderer.CaptureFrame(width, height, position, Target - position, new Vector3D(0, 1, 0), 62);
                await Task.Run(() => render(frame, token));
                if (token.IsCancellationRequested || !IsLoaded)
                    return;
                if (_softwareBitmap == null || _softwareBitmap.PixelWidth != width || _softwareBitmap.PixelHeight != height)
                {
                    _softwareBitmap = new WriteableBitmap(width, height, 96, 96, PixelFormats.Pbgra32, null);
                    SoftwareView.Source = _softwareBitmap;
                }
                _softwareBitmap.WritePixels(new Int32Rect(0, 0, width, height), frame, width * 4, 0);
            }
            catch (Exception ex)
            {
                if (!token.IsCancellationRequested)
                    App.Logger.WriteLine(LOG_IDENT, "The FastFlag preview could not be drawn: " + ex.Message);
            }
            finally
            {
                _softwareBusy = false;
            }
        }

        private static void AddFace(MeshGeometry3D mesh, Matrix3D transform, Point3D a, Point3D b, Point3D c, Point3D d, int tile)
        {
            int start = mesh.Positions.Count;
            Point3D wa = transform.Transform(a);
            Point3D wb = transform.Transform(b);
            Point3D wc = transform.Transform(c);
            Point3D wd = transform.Transform(d);
            mesh.Positions.Add(wa);
            mesh.Positions.Add(wb);
            mesh.Positions.Add(wc);
            mesh.Positions.Add(wd);
            if (tile > 0)
            {
                mesh.TextureCoordinates.Add(new Point(wa.X / tile, wa.Z / tile));
                mesh.TextureCoordinates.Add(new Point(wb.X / tile, wb.Z / tile));
                mesh.TextureCoordinates.Add(new Point(wc.X / tile, wc.Z / tile));
                mesh.TextureCoordinates.Add(new Point(wd.X / tile, wd.Z / tile));
            }
            mesh.TriangleIndices.Add(start);
            mesh.TriangleIndices.Add(start + 1);
            mesh.TriangleIndices.Add(start + 2);
            mesh.TriangleIndices.Add(start);
            mesh.TriangleIndices.Add(start + 2);
            mesh.TriangleIndices.Add(start + 3);
        }

        private static void AddBox(MeshGeometry3D mesh, Matrix3D transform, Vector3D size, int tile)
        {
            double x = size.X / 2, y = size.Y / 2, z = size.Z / 2;
            AddFace(mesh, transform, new(-x, y, -z), new(-x, y, z), new(x, y, z), new(x, y, -z), tile);
            if (tile > 0)
                return;
            AddFace(mesh, transform, new(-x, -y, z), new(-x, -y, -z), new(x, -y, -z), new(x, -y, z), 0);
            AddFace(mesh, transform, new(-x, -y, z), new(x, -y, z), new(x, y, z), new(-x, y, z), 0);
            AddFace(mesh, transform, new(x, -y, -z), new(-x, -y, -z), new(-x, y, -z), new(x, y, -z), 0);
            AddFace(mesh, transform, new(x, -y, z), new(x, -y, -z), new(x, y, -z), new(x, y, z), 0);
            AddFace(mesh, transform, new(-x, -y, -z), new(-x, -y, z), new(-x, y, z), new(-x, y, -z), 0);
        }

        private static void AddWedge(MeshGeometry3D mesh, Matrix3D transform, Vector3D size)
        {
            double x = size.X / 2, y = size.Y / 2, z = size.Z / 2;
            AddFace(mesh, transform, new(-x, -y, z), new(-x, -y, -z), new(x, -y, -z), new(x, -y, z), 0);
            AddFace(mesh, transform, new(-x, -y, -z), new(-x, y, z), new(x, y, z), new(x, -y, -z), 0);
            AddFace(mesh, transform, new(-x, -y, z), new(x, -y, z), new(x, y, z), new(-x, y, z), 0);
            int start = mesh.Positions.Count;
            mesh.Positions.Add(transform.Transform(new Point3D(x, -y, -z)));
            mesh.Positions.Add(transform.Transform(new Point3D(x, y, z)));
            mesh.Positions.Add(transform.Transform(new Point3D(x, -y, z)));
            mesh.Positions.Add(transform.Transform(new Point3D(-x, -y, z)));
            mesh.Positions.Add(transform.Transform(new Point3D(-x, y, z)));
            mesh.Positions.Add(transform.Transform(new Point3D(-x, -y, -z)));
            foreach (int index in new[] { 0, 1, 2, 3, 4, 5 })
                mesh.TriangleIndices.Add(start + index);
        }

        private static void AddSphere(MeshGeometry3D mesh, Matrix3D transform, Vector3D size, int segments)
        {
            int rings = Math.Max(3, segments / 2);
            int start = mesh.Positions.Count;
            for (int ring = 0; ring <= rings; ring++)
            {
                double phi = Math.PI * ring / rings;
                for (int segment = 0; segment <= segments; segment++)
                {
                    double theta = 2 * Math.PI * segment / segments;
                    Point3D point = new(
                        Math.Sin(phi) * Math.Cos(theta) * size.X / 2,
                        Math.Cos(phi) * size.Y / 2,
                        Math.Sin(phi) * Math.Sin(theta) * size.Z / 2);
                    mesh.Positions.Add(transform.Transform(point));
                }
            }
            int stride = segments + 1;
            for (int ring = 0; ring < rings; ring++)
            {
                for (int segment = 0; segment < segments; segment++)
                {
                    int a = start + ring * stride + segment;
                    int b = a + stride;
                    mesh.TriangleIndices.Add(a);
                    mesh.TriangleIndices.Add(a + 1);
                    mesh.TriangleIndices.Add(b);
                    mesh.TriangleIndices.Add(a + 1);
                    mesh.TriangleIndices.Add(b + 1);
                    mesh.TriangleIndices.Add(b);
                }
            }
        }

        private static void AddCylinder(MeshGeometry3D mesh, Matrix3D transform, Vector3D size, int segments)
        {
            double half = size.X / 2, ry = size.Y / 2, rz = size.Z / 2;
            int start = mesh.Positions.Count;
            for (int segment = 0; segment <= segments; segment++)
            {
                double theta = 2 * Math.PI * segment / segments;
                double y = Math.Cos(theta) * ry, z = Math.Sin(theta) * rz;
                mesh.Positions.Add(transform.Transform(new Point3D(-half, y, z)));
                mesh.Positions.Add(transform.Transform(new Point3D(half, y, z)));
            }
            for (int segment = 0; segment < segments; segment++)
            {
                int a = start + segment * 2;
                mesh.TriangleIndices.Add(a);
                mesh.TriangleIndices.Add(a + 2);
                mesh.TriangleIndices.Add(a + 1);
                mesh.TriangleIndices.Add(a + 1);
                mesh.TriangleIndices.Add(a + 2);
                mesh.TriangleIndices.Add(a + 3);
            }
            foreach (double side in new[] { -half, half })
            {
                int center = mesh.Positions.Count;
                mesh.Positions.Add(transform.Transform(new Point3D(side, 0, 0)));
                for (int segment = 0; segment <= segments; segment++)
                {
                    double theta = 2 * Math.PI * segment / segments;
                    mesh.Positions.Add(transform.Transform(new Point3D(side, Math.Cos(theta) * ry, Math.Sin(theta) * rz)));
                }
                for (int segment = 0; segment < segments; segment++)
                {
                    mesh.TriangleIndices.Add(center);
                    mesh.TriangleIndices.Add(side < 0 ? center + segment + 1 : center + segment + 2);
                    mesh.TriangleIndices.Add(side < 0 ? center + segment + 2 : center + segment + 1);
                }
            }
        }
    }
}
