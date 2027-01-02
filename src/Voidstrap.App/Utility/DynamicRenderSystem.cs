using System;
using System.Buffers;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.ComponentModel;
using System.IO;
using System.Net.Http;
using System.Runtime.CompilerServices;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Media.Imaging;
using System.Windows.Threading;

namespace Voidstrap.Utility
{
    public static class DynamicRenderSystem
    {
        private const double PreloadMarginPx = 400.0;
        private const double FarReleaseMarginPx = 3000.0;
        private const int MaxDecodeWidth = 1024;
        internal const int FallbackDecodeWidth = 512;
        private const double WideImageAspect = 16.0 / 9.0;
        private static readonly int MaxCacheEntries = Platform.IsLinux ? 96 : 192;
        private static readonly long MaxCacheBytes = Platform.IsLinux ? 8L * 1024 * 1024 : 40L * 1024 * 1024;
        private const long MaxDownloadBytes = 8L * 1024 * 1024;
        private static readonly long MaxByteCacheBytes = Platform.IsLinux ? 1L * 1024 * 1024 : 4L * 1024 * 1024;
        private static readonly int DecodeConcurrency = Platform.UsesPortableUi
            ? Math.Clamp(Environment.ProcessorCount / 2, 2, 4)
            : Math.Clamp(Environment.ProcessorCount / 2, 2, 6);

        private static readonly Duration FadeDuration = TimeSpan.FromMilliseconds(200);
        private static readonly QuadraticEase FadeEase = CreateFadeEase();

        private static QuadraticEase CreateFadeEase()
        {
            QuadraticEase ease = new() { EasingMode = EasingMode.EaseOut };
            ease.Freeze();
            return ease;
        }

        public static readonly DependencyProperty LazyImageSourceProperty = DependencyProperty.RegisterAttached(
            "LazyImageSource",
            typeof(string),
            typeof(DynamicRenderSystem),
            new PropertyMetadata(null, OnLazyImageSourceChanged)
        );

        public static readonly DependencyProperty LinuxImageBrushSourceProperty = DependencyProperty.RegisterAttached(
            "LinuxImageBrushSource",
            typeof(string),
            typeof(DynamicRenderSystem),
            new PropertyMetadata(null, OnLinuxImageBrushSourceChanged)
        );

        public static readonly DependencyProperty LinuxImageBytesProperty = DependencyProperty.RegisterAttached(
            "LinuxImageBytes",
            typeof(object),
            typeof(DynamicRenderSystem),
            new PropertyMetadata(null, OnLinuxImageBytesChanged)
        );

        public static readonly DependencyProperty BrushImageSourceProperty = DependencyProperty.RegisterAttached(
            "BrushImageSource",
            typeof(string),
            typeof(DynamicRenderSystem),
            new PropertyMetadata(null, OnBrushImageSourceChanged)
        );

        public static readonly DependencyProperty BrushDecodeWidthProperty = DependencyProperty.RegisterAttached(
            "BrushDecodeWidth",
            typeof(int),
            typeof(DynamicRenderSystem),
            new PropertyMetadata(512)
        );

        public static readonly DependencyProperty IsBrushLoadingProperty = DependencyProperty.RegisterAttached(
            "IsBrushLoading",
            typeof(bool),
            typeof(DynamicRenderSystem),
            new PropertyMetadata(false)
        );

        public static void SetIsBrushLoading(DependencyObject element, bool value) => element.SetValue(IsBrushLoadingProperty, value);

        public static bool GetIsBrushLoading(DependencyObject element) => (bool)element.GetValue(IsBrushLoadingProperty);

        public static void SetBrushImageSource(DependencyObject element, string? value) =>
            element.SetValue(BrushImageSourceProperty, value);

        public static string? GetBrushImageSource(DependencyObject element) => element.GetValue(BrushImageSourceProperty) as string;

        public static void SetBrushDecodeWidth(DependencyObject element, int value) => element.SetValue(BrushDecodeWidthProperty, value);

        public static int GetBrushDecodeWidth(DependencyObject element) => (int)element.GetValue(BrushDecodeWidthProperty);

        private static void OnBrushImageSourceChanged(DependencyObject d, DependencyPropertyChangedEventArgs e)
        {
            if (d is System.Windows.Controls.Border host)
            {
                ForwardBrushImageSource(host);
                return;
            }
            if (d is not ImageBrush brush)
                return;
            brush.ImageSource = null;
            PresentLinuxBrushImage(brush, null);
            string? uri = e.NewValue as string;
            if (string.IsNullOrWhiteSpace(uri))
            {
                SetIsBrushLoading(brush, false);
                return;
            }
            int decodeWidth = GetBrushDecodeWidth(brush);
            BitmapSource? cached = CachePeek(CacheKey(uri, decodeWidth <= 0 ? 512 : decodeWidth));
            if (cached != null)
            {
                SetIsBrushLoading(brush, false);
                brush.ImageSource = cached;
                PresentLinuxBrushImage(brush, cached);
                return;
            }
            SetIsBrushLoading(brush, true);
            _ = LoadBrushImageAsync(brush, uri, decodeWidth);
        }

        private static void ForwardBrushImageSource(System.Windows.Controls.Border host)
        {
            if (host.Background is not ImageBrush brush || brush.IsFrozen)
            {
                host.Loaded -= OnBrushHostLoaded;
                host.Loaded += OnBrushHostLoaded;
                return;
            }
            if (host.ReadLocalValue(BrushDecodeWidthProperty) != DependencyProperty.UnsetValue)
                SetBrushDecodeWidth(brush, GetBrushDecodeWidth(host));
            if (Platform.UsesPortableUi)
                BrushImageHosts.AddOrUpdate(brush, host);
            SetBrushImageSource(brush, GetBrushImageSource(host));
        }

        public static readonly DependencyProperty PortableBrushImageProperty = DependencyProperty.RegisterAttached(
            "PortableBrushImage",
            typeof(ImageSource),
            typeof(DynamicRenderSystem),
            new PropertyMetadata(null, OnPortableBrushImageChanged)
        );

        public static void SetPortableBrushImage(DependencyObject element, ImageSource? value) =>
            element.SetValue(PortableBrushImageProperty, value);

        public static ImageSource? GetPortableBrushImage(DependencyObject element) =>
            element.GetValue(PortableBrushImageProperty) as ImageSource;

        private static void OnPortableBrushImageChanged(DependencyObject element, DependencyPropertyChangedEventArgs e)
        {
            if (!Platform.UsesPortableUi || element is not Border host)
                return;
            if (host.Background is ImageBrush brush)
            {
                PresentPortableBrushImage(host, brush, e.NewValue as ImageSource);
                return;
            }
            host.Dispatcher.BeginInvoke(
                DispatcherPriority.Loaded,
                new Action(() =>
                {
                    if (host.Background is ImageBrush ready)
                        PresentPortableBrushImage(host, ready, GetPortableBrushImage(host));
                })
            );
        }

        private static readonly ConditionalWeakTable<ImageBrush, System.Windows.Controls.Border> BrushImageHosts = new();

        // A brush never takes part in the layout, so the picture that stands in for it must not either. The clip belongs here
        // and not on the host, because the renderer draws a clipped element behind everything that comes before it.
        private sealed class BrushImageLayer : System.Windows.Controls.Decorator
        {
            public BrushImageLayer(System.Windows.Controls.Border host, Image view)
            {
                Host = host;
                View = view;
                Child = view;
                ClipToBounds = true;
                IsHitTestVisible = false;
                SizeChanged += OnBrushLayerSizeChanged;
            }

            public System.Windows.Controls.Border Host { get; }

            public Image View { get; }

            protected override Size MeasureOverride(Size constraint) => default;

            protected override Size ArrangeOverride(Size arrangeSize)
            {
                View.Measure(arrangeSize);
                View.Arrange(new Rect(arrangeSize));
                return arrangeSize;
            }
        }

        internal static void PresentPortableBrushImage(System.Windows.Controls.Border host, ImageBrush brush, ImageSource? image)
        {
            if (!Platform.UsesPortableUi)
                return;
            BrushImageHosts.AddOrUpdate(brush, host);
            PresentLinuxBrushImage(brush, image);
        }

        private static void PresentLinuxBrushImage(ImageBrush brush, ImageSource? image)
        {
            if (!Platform.UsesPortableUi || !BrushImageHosts.TryGetValue(brush, out System.Windows.Controls.Border? host))
                return;

            BrushImageLayer? layer = FindBrushLayer(host);
            if (layer == null && image == null)
                return;
            if (layer == null)
            {
                layer = new BrushImageLayer(host, new Image { RenderTransformOrigin = new Point(0.5, 0.5) });
                RenderOptions.SetBitmapScalingMode(layer.View, RenderOptions.GetBitmapScalingMode(host));
                UIElement? placeholder = host.Child;
                if (placeholder == null)
                {
                    host.Child = layer;
                }
                else
                {
                    host.Child = null;
                    Grid layers = new();
                    layers.Children.Add(layer);
                    layers.Children.Add(placeholder);
                    host.Child = layers;
                }
            }
            if (image != null)
            {
                ApplyBrushLayerClip(layer);
                Voidstrap.UI.CornerStyle.TrackClip(host, RefreshBrushHostClip);
            }
            else
            {
                Voidstrap.UI.CornerStyle.UntrackClip(host);
            }
            Image view = layer.View;
            view.Stretch = brush.Stretch;
            view.RenderTransform = brush.RelativeTransform;
            view.HorizontalAlignment = brush.AlignmentX switch
            {
                AlignmentX.Left => HorizontalAlignment.Left,
                AlignmentX.Right => HorizontalAlignment.Right,
                _ => HorizontalAlignment.Center,
            };
            view.VerticalAlignment = brush.AlignmentY switch
            {
                AlignmentY.Top => VerticalAlignment.Top,
                AlignmentY.Bottom => VerticalAlignment.Bottom,
                _ => VerticalAlignment.Center,
            };
            view.Opacity = brush.Opacity;
            view.Source = image;
        }

        private static BrushImageLayer? FindBrushLayer(System.Windows.Controls.Border host) =>
            host.Child is Grid { Children.Count: > 0 } layers ? layers.Children[0] as BrushImageLayer : host.Child as BrushImageLayer;

        private static void OnBrushLayerSizeChanged(object sender, SizeChangedEventArgs e) => ApplyBrushLayerClip((BrushImageLayer)sender);

        private static void RefreshBrushHostClip(FrameworkElement element)
        {
            if (FindBrushLayer((System.Windows.Controls.Border)element) is { } layer)
                ApplyBrushLayerClip(layer);
        }

        private static void ApplyBrushLayerClip(BrushImageLayer layer)
        {
            CornerRadius radius = layer.Host.CornerRadius;
            double width = layer.ActualWidth;
            double height = layer.ActualHeight;
            if (width <= 0.0 || height <= 0.0)
                return;
            double maxRadius = Math.Min(width / 2.0, height / 2.0);
            double topLeft = Math.Max(0.0, Math.Min(radius.TopLeft, maxRadius));
            double topRight = Math.Max(0.0, Math.Min(radius.TopRight, maxRadius));
            double bottomRight = Math.Max(0.0, Math.Min(radius.BottomRight, maxRadius));
            double bottomLeft = Math.Max(0.0, Math.Min(radius.BottomLeft, maxRadius));
            if (topLeft <= 0.0 && topRight <= 0.0 && bottomRight <= 0.0 && bottomLeft <= 0.0)
            {
                layer.Clip = null;
                return;
            }

            Rect bounds = new(0.0, 0.0, width, height);
            Geometry clip;
            if (topLeft == topRight && topLeft == bottomRight && topLeft == bottomLeft)
            {
                clip = new RectangleGeometry(bounds, topLeft, topLeft);
            }
            else
            {
                StreamGeometry path = new();
                using (StreamGeometryContext context = path.Open())
                {
                    context.BeginFigure(new Point(topLeft, 0.0), true, true);
                    context.LineTo(new Point(width - topRight, 0.0), true, false);
                    if (topRight > 0.0)
                    {
                        context.ArcTo(
                            new Point(width, topRight),
                            new Size(topRight, topRight),
                            0.0,
                            false,
                            SweepDirection.Clockwise,
                            true,
                            false
                        );
                    }
                    else
                    {
                        context.LineTo(new Point(width, 0.0), true, false);
                    }
                    context.LineTo(new Point(width, height - bottomRight), true, false);
                    if (bottomRight > 0.0)
                    {
                        context.ArcTo(
                            new Point(width - bottomRight, height),
                            new Size(bottomRight, bottomRight),
                            0.0,
                            false,
                            SweepDirection.Clockwise,
                            true,
                            false
                        );
                    }
                    else
                    {
                        context.LineTo(new Point(width, height), true, false);
                    }
                    context.LineTo(new Point(bottomLeft, height), true, false);
                    if (bottomLeft > 0.0)
                    {
                        context.ArcTo(
                            new Point(0.0, height - bottomLeft),
                            new Size(bottomLeft, bottomLeft),
                            0.0,
                            false,
                            SweepDirection.Clockwise,
                            true,
                            false
                        );
                    }
                    else
                    {
                        context.LineTo(new Point(0.0, height), true, false);
                    }
                    context.LineTo(new Point(0.0, topLeft), true, false);
                    if (topLeft > 0.0)
                    {
                        context.ArcTo(
                            new Point(topLeft, 0.0),
                            new Size(topLeft, topLeft),
                            0.0,
                            false,
                            SweepDirection.Clockwise,
                            true,
                            false
                        );
                    }
                    else
                    {
                        context.LineTo(new Point(0.0, 0.0), true, false);
                    }
                }
                clip = path;
            }
            clip.Freeze();
            layer.Clip = clip;
        }

        private static void OnBrushHostLoaded(object sender, RoutedEventArgs e)
        {
            if (sender is not System.Windows.Controls.Border host)
                return;
            host.Loaded -= OnBrushHostLoaded;
            if (host.Background is ImageBrush { IsFrozen: false })
                ForwardBrushImageSource(host);
        }

        private static async Task LoadBrushImageAsync(ImageBrush brush, string uri, int decodeWidth)
        {
            try
            {
                BitmapSource? image = await GetOrDecodeAsync(uri, decodeWidth <= 0 ? 512 : decodeWidth).ConfigureAwait(false);
                if (brush.Dispatcher.HasShutdownStarted || brush.Dispatcher.HasShutdownFinished)
                    return;
                await brush.Dispatcher.InvokeAsync(
                    () =>
                    {
                        if (!string.Equals(GetBrushImageSource(brush), uri, StringComparison.Ordinal))
                            return;
                        if (image != null)
                        {
                            brush.ImageSource = image;
                            PresentLinuxBrushImage(brush, image);
                        }
                        SetIsBrushLoading(brush, false);
                    },
                    DispatcherPriority.Background
                );
            }
            catch (Exception ex)
            {
                App.Logger?.WriteWarning("DynamicRenderSystem", "A brush image could not be loaded: " + ex.Message);
                TryClearLoadingFlag(brush, uri);
            }
        }

        private static void TryClearLoadingFlag(ImageBrush brush, string uri)
        {
            try
            {
                if (brush.Dispatcher.HasShutdownStarted || brush.Dispatcher.HasShutdownFinished)
                    return;
                _ = brush.Dispatcher.InvokeAsync(
                    () =>
                    {
                        if (string.Equals(GetBrushImageSource(brush), uri, StringComparison.Ordinal))
                            SetIsBrushLoading(brush, false);
                    },
                    DispatcherPriority.Background
                );
            }
            catch { }
        }

        public static void SetLazyImageSource(DependencyObject element, string? value) => element.SetValue(LazyImageSourceProperty, value);

        public static string GetLazyImageSource(DependencyObject element) => (string)element.GetValue(LazyImageSourceProperty);

        public static void SetLinuxImageBrushSource(DependencyObject element, string value) =>
            element.SetValue(LinuxImageBrushSourceProperty, value);

        public static string GetLinuxImageBrushSource(DependencyObject element) => (string)element.GetValue(LinuxImageBrushSourceProperty);

        public static void SetLinuxImageBytes(DependencyObject element, object? value) => element.SetValue(LinuxImageBytesProperty, value);

        public static object? GetLinuxImageBytes(DependencyObject element) => element.GetValue(LinuxImageBytesProperty);

        private static void OnLinuxImageBrushSourceChanged(DependencyObject d, DependencyPropertyChangedEventArgs e)
        {
            if (!Platform.UsesPortableUi)
                return;
            string? uri = e.NewValue as string;
            if (string.IsNullOrWhiteSpace(uri))
                return;
            _ = LoadLinuxImageBrushAsync(d, uri);
        }

        private static void OnLinuxImageBytesChanged(DependencyObject d, DependencyPropertyChangedEventArgs e)
        {
            if (!Platform.UsesPortableUi || d is not Image image || e.NewValue is not byte[] bytes || bytes.Length == 0)
                return;
            LinuxImageState state = LinuxImageStates.GetOrCreateValue(image);
            CancelLinuxImageLoad(state);
            state.Cancellation = new CancellationTokenSource();
            int generation = ++state.Generation;
            int decodeWidth = LinuxDecodeWidthFor(image);
            _ = LoadLinuxImageBytesAsync(image, state, bytes, decodeWidth, generation, state.Cancellation.Token);
        }

        private static async Task LoadLinuxImageBytesAsync(
            Image image,
            LinuxImageState state,
            byte[] bytes,
            int decodeWidth,
            int generation,
            CancellationToken token
        )
        {
            try
            {
                BitmapSource? decoded = await AppImage.DecodeBytesAsync(bytes, decodeWidth, token).ConfigureAwait(false);
                if (
                    decoded == null
                    || token.IsCancellationRequested
                    || image.Dispatcher.HasShutdownStarted
                    || image.Dispatcher.HasShutdownFinished
                )
                    return;
                await image.Dispatcher.InvokeAsync(
                    () =>
                    {
                        if (
                            state.Generation == generation
                            && !token.IsCancellationRequested
                            && ReferenceEquals(GetLinuxImageBytes(image), bytes)
                        )
                            image.Source = decoded;
                    },
                    DispatcherPriority.Background,
                    token
                );
            }
            catch (OperationCanceledException) { }
            catch (Exception ex)
            {
                App.Logger?.WriteWarning("DynamicRenderSystem::LinuxImageBytes", "Forum image decode failed: " + ex.Message.Split('\n')[0]);
            }
        }

        private static async Task LoadLinuxImageBrushAsync(DependencyObject target, string uri)
        {
            BitmapSource? image = await GetOrDecodeAsync(uri, 512).ConfigureAwait(false);
            if (image == null || target.Dispatcher.HasShutdownStarted || target.Dispatcher.HasShutdownFinished)
                return;
            await target.Dispatcher.InvokeAsync(
                () =>
                {
                    if (!string.Equals(GetLinuxImageBrushSource(target), uri, StringComparison.Ordinal))
                        return;
                    ImageBrush? current = target switch
                    {
                        Border border => border.Background as ImageBrush,
                        Panel panel => panel.Background as ImageBrush,
                        Control control => control.Background as ImageBrush,
                        System.Windows.Shapes.Shape shape => shape.Fill as ImageBrush,
                        _ => null,
                    };
                    ImageBrush brush = CopyImageBrush(current);
                    brush.ImageSource = image;
                    switch (target)
                    {
                        case Border border:
                            border.Background = brush;
                            break;
                        case Panel panel:
                            panel.Background = brush;
                            break;
                        case Control control:
                            control.Background = brush;
                            break;
                        case System.Windows.Shapes.Shape shape:
                            shape.Fill = brush;
                            break;
                    }
                },
                DispatcherPriority.Background
            );
        }

        private static ImageBrush CopyImageBrush(ImageBrush? source)
        {
            if (source == null)
                return new ImageBrush { Stretch = Stretch.UniformToFill };
            return new ImageBrush
            {
                AlignmentX = source.AlignmentX,
                AlignmentY = source.AlignmentY,
                Opacity = source.Opacity,
                Stretch = source.Stretch,
                TileMode = source.TileMode,
                Viewbox = source.Viewbox,
                ViewboxUnits = source.ViewboxUnits,
                Viewport = source.Viewport,
                ViewportUnits = source.ViewportUnits,
            };
        }

        private sealed class LinuxImageState
        {
            public CancellationTokenSource? Cancellation;
            public int Generation;
            public bool Listening;
        }

        private static readonly ConditionalWeakTable<Image, LinuxImageState> LinuxImageStates = new();
        private static readonly DependencyPropertyDescriptor? ImageSourceDescriptor = DependencyPropertyDescriptor.FromProperty(
            Image.SourceProperty,
            typeof(Image)
        );
        private static bool _linuxImageGuardInstalled;

        private static readonly Voidstrap.UI.LinuxWatchedElements<Image> WatchedLinuxImages = new(StopWatchingLinuxImage);

        public static void InstallLinuxImageGuard()
        {
            if (!Platform.UsesPortableUi || _linuxImageGuardInstalled)
                return;
            _linuxImageGuardInstalled = true;
            EventManager.RegisterClassHandler(typeof(Image), FrameworkElement.LoadedEvent, new RoutedEventHandler(OnLinuxImageLoaded));
            EventManager.RegisterClassHandler(typeof(Image), FrameworkElement.UnloadedEvent, new RoutedEventHandler(OnLinuxImageUnloaded));
        }

        private static void OnLinuxImageLoaded(object sender, RoutedEventArgs e)
        {
            if (sender is not Image image)
                return;
            LinuxImageState state = LinuxImageStates.GetOrCreateValue(image);
            if (!state.Listening && ImageSourceDescriptor != null)
            {
                WatchedLinuxImages.Add(image);
                ImageSourceDescriptor.AddValueChanged(image, OnLinuxImageSourceChanged);
                state.Listening = true;
            }
            ReplaceUriBackedImage(image, state);
        }

        private static void OnLinuxImageUnloaded(object sender, RoutedEventArgs e)
        {
            if (sender is not Image image)
                return;
            WatchedLinuxImages.Remove(image);
            StopWatchingLinuxImage(image);
        }

        private static void StopWatchingLinuxImage(Image image)
        {
            if (!LinuxImageStates.TryGetValue(image, out LinuxImageState? state))
                return;
            if (state.Listening && ImageSourceDescriptor != null)
            {
                ImageSourceDescriptor.RemoveValueChanged(image, OnLinuxImageSourceChanged);
                state.Listening = false;
            }
            CancelLinuxImageLoad(state);
        }

        private static void OnLinuxImageSourceChanged(object? sender, EventArgs e)
        {
            if (sender is Image image)
                ReplaceUriBackedImage(image, LinuxImageStates.GetOrCreateValue(image));
        }

        private static void ReplaceUriBackedImage(Image image, LinuxImageState state)
        {
            if (image.Source is not BitmapImage bitmap || bitmap.UriSource == null)
                return;
            Uri uri = bitmap.UriSource.IsAbsoluteUri
                ? bitmap.UriSource
                : new Uri("pack://application:,,,/" + bitmap.UriSource.OriginalString.TrimStart('/'), UriKind.Absolute);
            CancelLinuxImageLoad(state);
            state.Cancellation = new CancellationTokenSource();
            int generation = ++state.Generation;
            _ = ReplaceUriBackedImageAsync(image, state, uri, generation, state.Cancellation.Token);
        }

        private static async Task ReplaceUriBackedImageAsync(
            Image image,
            LinuxImageState state,
            Uri uri,
            int generation,
            CancellationToken token
        )
        {
            try
            {
                BitmapSource? decoded = await AppImage.LoadAsync(uri.OriginalString, LinuxDecodeWidthFor(image), token).ConfigureAwait(false);
                if (
                    decoded == null
                    || token.IsCancellationRequested
                    || image.Dispatcher.HasShutdownStarted
                    || image.Dispatcher.HasShutdownFinished
                )
                    return;
                await image.Dispatcher.InvokeAsync(
                    () =>
                    {
                        if (state.Generation != generation || token.IsCancellationRequested)
                            return;
                        image.Source = decoded;
                    },
                    DispatcherPriority.Background,
                    token
                );
            }
            catch (OperationCanceledException) { }
            catch (Exception ex)
            {
                App.Logger?.WriteWarning(
                    "DynamicRenderSystem::ReplaceUriBackedImageAsync",
                    "Image load failed for " + uri + ": " + ex.Message.Split('\n')[0]
                );
            }
        }

        private static void CancelLinuxImageLoad(LinuxImageState state)
        {
            CancellationTokenSource? cancellation = state.Cancellation;
            state.Cancellation = null;
            if (cancellation == null)
                return;
            cancellation.Cancel();
            cancellation.Dispose();
        }

        private static void OnLazyImageSourceChanged(DependencyObject d, DependencyPropertyChangedEventArgs e)
        {
            if (d is not Image img)
                return;
            img.Source = null;
            string? uri = e.NewValue as string;
            if (string.IsNullOrEmpty(uri))
                return;
            img.Visibility = Visibility.Visible;
            int width = DecodeWidthFor(img);
            if (PeekLoaded(uri, width > 0 ? width : FallbackDecodeWidth) is BitmapSource ready)
                img.Source = ready;
            if (img.IsLoaded)
            {
                Register(img, uri);
            }
            else
            {
                img.Loaded -= OnLazyImageLoaded;
                img.Loaded += OnLazyImageLoaded;
            }
        }

        private static void OnLazyImageLoaded(object sender, RoutedEventArgs e)
        {
            if (sender is not Image img)
                return;
            img.Loaded -= OnLazyImageLoaded;
            Register(img, GetLazyImageSource(img));
        }

        private sealed class Entry
        {
            public WeakReference<Image> Img = null!;
            public string Uri = null!;
            public bool Loaded;
            public bool Loading;
            public long RetryAfter;
            public int Attempts;
            public int DecodeWidth;
        }

        private sealed class Watcher
        {
            public readonly List<Entry> Items = new();
            public bool EvalQueued;
            public bool TrailingQueued;
            public long LastEvaluationTicks;
        }

        private static readonly Dictionary<ScrollViewer, Watcher> _watchers = new();

        private static readonly System.Runtime.CompilerServices.ConditionalWeakTable<Image, Entry> _entries = new();

        private static void Register(Image img, string uri)
        {
            try
            {
                if (img == null || string.IsNullOrEmpty(uri))
                    return;
                ScrollViewer? sv = FindScrollViewer(img);
                if (sv == null)
                {
                    _ = LoadIntoAsync(img, uri);
                    return;
                }
                if (!_watchers.TryGetValue(sv, out Watcher? w))
                {
                    w = new Watcher();
                    _watchers[sv] = w;
                    sv.ScrollChanged += OnScrollChanged;
                    sv.Unloaded += OnScrollViewerUnloaded;
                }
                for (int i = w.Items.Count - 1; i >= 0; i--)
                {
                    if (w.Items[i].Img.TryGetTarget(out Image? existing) && ReferenceEquals(existing, img))
                        w.Items.RemoveAt(i);
                }
                img.IsVisibleChanged -= OnLazyImageIsVisibleChanged;
                img.IsVisibleChanged += OnLazyImageIsVisibleChanged;
                img.SizeChanged -= OnLazyImageSizeChanged;
                img.SizeChanged += OnLazyImageSizeChanged;
                Entry entry = new Entry
                {
                    Img = new WeakReference<Image>(img),
                    Uri = uri,
                    Loaded = false,
                    DecodeWidth = DecodeWidthFor(img),
                };
                w.Items.Add(entry);
                _entries.AddOrUpdate(img, entry);
                QueueEval(sv, w);
            }
            catch
            {
                _ = LoadIntoAsync(img, uri);
            }
        }

        private static void OnLazyImageIsVisibleChanged(object sender, DependencyPropertyChangedEventArgs e)
        {
            if (
                sender is Image { IsVisible: true } img
                && FindScrollViewer(img) is ScrollViewer sv
                && _watchers.TryGetValue(sv, out Watcher? w)
            )
                QueueEval(sv, w);
        }

        private static void OnLazyImageSizeChanged(object sender, SizeChangedEventArgs e)
        {
            if (sender is not Image img || !_entries.TryGetValue(img, out Entry? entry) || !entry.Loaded)
                return;
            int wanted = DecodeWidthFor(img);
            if (wanted <= entry.DecodeWidth)
                return;
            entry.DecodeWidth = wanted;
            entry.Loaded = false;
            if (FindScrollViewer(img) is ScrollViewer sv && _watchers.TryGetValue(sv, out Watcher? w))
                QueueEval(sv, w);
        }

        private static void OnScrollChanged(object sender, ScrollChangedEventArgs e)
        {
            if (sender is ScrollViewer sv && _watchers.TryGetValue(sv, out Watcher? w))
            {
                long now = Environment.TickCount64;
                if (now - w.LastEvaluationTicks < (Platform.UsesPortableUi ? 80 : 40))
                {
                    ScheduleTrailingEval(sv, w);
                    return;
                }
                w.LastEvaluationTicks = now;
                QueueEval(sv, w);
            }
        }

        private static void ScheduleTrailingEval(ScrollViewer sv, Watcher w)
        {
            if (w.TrailingQueued)
                return;
            w.TrailingQueued = true;
            _ = RunTrailingEvalAsync(sv, w);
        }

        private static async Task RunTrailingEvalAsync(ScrollViewer sv, Watcher w)
        {
            try
            {
                await Task.Delay(90).ConfigureAwait(false);
                if (sv.Dispatcher.HasShutdownStarted || sv.Dispatcher.HasShutdownFinished)
                    return;
                await sv.Dispatcher.BeginInvoke(
                    DispatcherPriority.Loaded,
                    (Action)
                        delegate
                        {
                            w.TrailingQueued = false;
                            if (_watchers.TryGetValue(sv, out Watcher? current) && ReferenceEquals(current, w))
                            {
                                w.LastEvaluationTicks = Environment.TickCount64;
                                QueueEval(sv, w);
                            }
                        }
                );
            }
            catch
            {
                w.TrailingQueued = false;
            }
        }

        private static void OnScrollViewerUnloaded(object sender, RoutedEventArgs e)
        {
            if (sender is not ScrollViewer sv)
                return;
            sv.ScrollChanged -= OnScrollChanged;
            sv.Unloaded -= OnScrollViewerUnloaded;
            sv.SizeChanged -= OnScrollViewerSizeChanged;
            if (_watchers.Remove(sv, out Watcher? w))
            {
                foreach (Entry entry in w.Items)
                {
                    if (!entry.Img.TryGetTarget(out Image? img))
                        continue;
                    img.Loaded -= OnLazyImageLoaded;
                    img.Loaded += OnLazyImageLoaded;
                }
            }
        }

        private static void OnScrollViewerSizeChanged(object sender, SizeChangedEventArgs e)
        {
            if (sender is not ScrollViewer sv)
                return;
            sv.SizeChanged -= OnScrollViewerSizeChanged;
            if (_watchers.TryGetValue(sv, out Watcher? w))
                QueueEval(sv, w);
        }

        private static void QueueEval(ScrollViewer sv, Watcher w)
        {
            if (w.EvalQueued)
                return;
            w.EvalQueued = true;
            sv.Dispatcher.BeginInvoke(
                DispatcherPriority.Loaded,
                (Action)
                    delegate
                    {
                        w.EvalQueued = false;
                        Evaluate(sv, w);
                    }
            );
        }

        private static void QueueEval(Entry entry)
        {
            if (entry.Img.TryGetTarget(out Image? img) && FindScrollViewer(img) is ScrollViewer sv && _watchers.TryGetValue(sv, out Watcher? w))
                QueueEval(sv, w);
        }

        private static void Evaluate(ScrollViewer sv, Watcher w)
        {
            try
            {
                if (w.Items.Count == 0)
                    return;
                double vpW = sv.ActualWidth;
                double vpH = sv.ActualHeight;
                if (vpW <= 0.0 && vpH <= 0.0)
                {
                    sv.SizeChanged -= OnScrollViewerSizeChanged;
                    sv.SizeChanged += OnScrollViewerSizeChanged;
                    return;
                }
                Rect near = new Rect(0, 0, vpW, vpH);
                near.Inflate(PreloadMarginPx, PreloadMarginPx);
                Rect far = new Rect(0, 0, vpW, vpH);
                far.Inflate(FarReleaseMarginPx, FarReleaseMarginPx);

                for (int i = w.Items.Count - 1; i >= 0; i--)
                {
                    Entry entry = w.Items[i];
                    if (!entry.Img.TryGetTarget(out Image? img))
                    {
                        w.Items.RemoveAt(i);
                        continue;
                    }
                    if (!img.IsVisible)
                        continue;

                    Rect bounds;
                    try
                    {
                        GeneralTransform t = img.TransformToVisual(sv);
                        bounds = t.TransformBounds(
                            new Rect(0, 0, img.ActualWidth > 0 ? img.ActualWidth : 1, img.ActualHeight > 0 ? img.ActualHeight : 1)
                        );
                    }
                    catch
                    {
                        if (!entry.Loaded)
                            StartEntryLoad(entry, img);
                        continue;
                    }

                    if (!entry.Loaded && near.IntersectsWith(bounds))
                        StartEntryLoad(entry, img);
                    else if (entry.Loaded && !far.IntersectsWith(bounds) && CachePeek(CacheKey(entry.Uri, entry.DecodeWidth)) != null)
                    {
                        entry.Loaded = false;
                        img.Source = null;
                    }
                }
            }
            catch { }
        }

        private static ScrollViewer? FindScrollViewer(DependencyObject node)
        {
            try
            {
                DependencyObject current = VisualTreeHelper.GetParent(node);
                while (current != null)
                {
                    if (current is ScrollViewer sv)
                        return sv;
                    current = VisualTreeHelper.GetParent(current);
                }
            }
            catch { }
            return null;
        }

        private static async Task LoadIntoAsync(Image img, string uri)
        {
            if (img == null || string.IsNullOrEmpty(uri))
                return;
            int decodeWidth = DecodeWidthFor(img);
            if (decodeWidth <= 0)
            {
                await img.Dispatcher.InvokeAsync(static () => { }, DispatcherPriority.Loaded);
                decodeWidth = DecodeWidthFor(img);
            }
            if (decodeWidth <= 0)
                decodeWidth = FallbackDecodeWidth;
            BitmapSource? bmp = await GetOrDecodeAsync(uri, decodeWidth).ConfigureAwait(false);
            EnqueueAssign(img, uri, bmp);
        }

        private static void StartEntryLoad(Entry entry, Image img)
        {
            if (entry.Loading || Environment.TickCount64 < entry.RetryAfter)
                return;
            int wanted = DecodeWidthFor(img);
            if (wanted > 0)
                entry.DecodeWidth = Math.Max(entry.DecodeWidth, wanted);
            else if (entry.DecodeWidth <= 0)
                entry.DecodeWidth = FallbackDecodeWidth;
            if (CacheGet(CacheKey(entry.Uri, entry.DecodeWidth)) is BitmapSource ready)
            {
                if (!ReferenceEquals(img.Source, ready))
                    img.Source = ready;
                entry.Loaded = true;
                return;
            }
            entry.Loading = true;
            _ = LoadEntryAsync(img.Dispatcher, entry, entry.DecodeWidth);
        }

        private static async Task LoadEntryAsync(Dispatcher dispatcher, Entry entry, int decodeWidth)
        {
            BitmapSource? bmp = await GetOrDecodeAsync(entry.Uri, decodeWidth).ConfigureAwait(false);
            if (entry.Img.TryGetTarget(out Image? img))
                EnqueueAssign(img, entry.Uri, bmp);
            await dispatcher.InvokeAsync(
                () =>
                {
                    entry.Loading = false;
                    entry.Loaded = bmp != null && decodeWidth >= entry.DecodeWidth;
                    if (bmp != null && !entry.Loaded)
                        QueueEval(entry);
                    entry.Attempts = bmp == null ? entry.Attempts + 1 : 0;
                    entry.RetryAfter = bmp == null ? Environment.TickCount64 + RetryDelayMs(entry.Attempts) : 0;
                },
                DispatcherPriority.Loaded
            );
            if (bmp != null)
                return;
            await Task.Delay(RetryDelayMs(entry.Attempts)).ConfigureAwait(false);
            await dispatcher.InvokeAsync(() => QueueEval(entry), DispatcherPriority.Loaded);
        }

        private static int RetryDelayMs(int attempts)
        {
            return Math.Min(30000, 3000 * Math.Max(1, attempts));
        }

        private static readonly object AssignLock = new object();
        private static readonly Dictionary<Dispatcher, List<(Image Img, string Uri, BitmapSource? Bmp)>> _assignQueues = new();
        private static readonly HashSet<Dispatcher> _assignPending = new();

        private static void EnqueueAssign(Image img, string uri, BitmapSource? bmp)
        {
            Dispatcher dispatcher = img.Dispatcher;
            bool queue = false;
            lock (AssignLock)
            {
                if (!_assignQueues.TryGetValue(dispatcher, out List<(Image, string, BitmapSource?)>? list))
                {
                    list = new List<(Image, string, BitmapSource?)>();
                    _assignQueues[dispatcher] = list;
                }
                list.Add((img, uri, bmp));
                if (_assignPending.Add(dispatcher))
                    queue = true;
            }
            if (queue)
                dispatcher.BeginInvoke(
                    Platform.UsesPortableUi ? DispatcherPriority.Background : DispatcherPriority.Render,
                    (Action)
                        delegate
                        {
                            FlushAssigns(dispatcher);
                        }
                );
        }

        private static void FlushAssigns(Dispatcher dispatcher)
        {
            List<(Image Img, string Uri, BitmapSource? Bmp)> batch;
            bool reschedule = false;
            lock (AssignLock)
            {
                if (!_assignQueues.TryGetValue(dispatcher, out List<(Image, string, BitmapSource?)>? list) || list.Count == 0)
                {
                    _assignPending.Remove(dispatcher);
                    return;
                }
                if (Platform.UsesPortableUi && list.Count > 12)
                {
                    batch = list.GetRange(0, 12);
                    list.RemoveRange(0, 12);
                    reschedule = true;
                }
                else
                {
                    batch = list;
                    _assignQueues.Remove(dispatcher);
                    _assignPending.Remove(dispatcher);
                }
            }
            foreach ((Image img, string uri, BitmapSource? bmp) in batch)
            {
                try
                {
                    if (GetLazyImageSource(img) != uri)
                        continue;
                    if (bmp != null)
                    {
                        img.Visibility = Visibility.Visible;
                        bool fresh = img.Source == null;
                        img.Source = bmp;
                        if (fresh)
                            img.BeginAnimation(UIElement.OpacityProperty, new DoubleAnimation(0, 1, FadeDuration) { EasingFunction = FadeEase });
                    }
                    else
                    {
                        img.Source = null;
                    }
                }
                catch { }
            }
            if (reschedule)
            {
                dispatcher.BeginInvoke(
                    DispatcherPriority.Background,
                    (Action)
                        delegate
                        {
                            FlushAssigns(dispatcher);
                        }
                );
            }
        }

        public static void Prefetch(string uri, int decodeWidth = 256)
        {
            if (string.IsNullOrEmpty(uri))
                return;
            _ = GetOrDecodeAsync(uri, decodeWidth);
        }

        public static void Prefetch(IEnumerable<string> uris, int decodeWidth = 256)
        {
            if (uris == null)
                return;
            foreach (string u in uris)
            {
                Prefetch(u, decodeWidth);
            }
        }

        private static int LinuxDecodeWidthFor(Image img) => DecodeWidthFor(img) is int width and > 0 ? width : 256;

        private static int DecodeWidthFor(Image img)
        {
            double w = 0;
            try
            {
                w = img.ActualWidth;
                if (w <= 0 || double.IsNaN(w))
                    w = img.Width;
                double h = img.ActualHeight;
                if (h <= 0 || double.IsNaN(h))
                    h = img.Height;
                if (double.IsNaN(w))
                    w = 0;
                if (img.Stretch == Stretch.UniformToFill && h > 0 && !double.IsNaN(h))
                    w = Math.Max(w, h * WideImageAspect);
                PresentationSource src = PresentationSource.FromVisual(img);
                double dpi = src?.CompositionTarget?.TransformToDevice.M11 ?? 1.0;
                w *= dpi;
            }
            catch { }
            if (double.IsNaN(w) || w <= 0)
                return 0;
            int px = (int)Math.Ceiling(w);
            return DecodeBucket(px);
        }

        public static void PrefetchFor(string? uri, double width, double height, double dpi)
        {
            if (!string.IsNullOrEmpty(uri))
                Prefetch(uri, DecodeBucket((int)Math.Ceiling(Math.Max(width, height * WideImageAspect) * dpi)));
        }

        internal static Task PrefetchAllAsync(IEnumerable<string> uris, double width, double height, double dpi)
        {
            double side = Math.Max(width, height * WideImageAspect);
            int[] sizes = (side <= 0 ? [FallbackDecodeWidth] : new[] { DecodeBucket((int)Math.Ceiling(side)), DecodeBucket((int)Math.Ceiling(side * dpi)) }).Distinct().ToArray();
            return Task.WhenAll(uris.SelectMany(uri => sizes.Select(size => GetOrDecodeAsync(uri, size))));
        }

        private static int DecodeBucket(int px)
        {
            if (px <= 64)
                return 64;
            if (px <= 128)
                return 128;
            if (px <= 256)
                return 256;
            if (px <= 512)
                return 512;
            return MaxDecodeWidth;
        }

        private static string CacheKey(string uri, int decodeWidth) => decodeWidth + "|" + uri;

        private static readonly object CacheLock = new object();
        private static readonly Dictionary<string, LinkedListNode<CacheItem>> _cache = new();
        private static readonly LinkedList<CacheItem> _lru = new();
        private static long _cacheBytes;
        private static int _cacheGeneration;
        private static readonly object InflightLock = new object();
        private static readonly Dictionary<string, Task<BitmapSource?>> _inflight = new();
        private static readonly SemaphoreSlim DecodeGate = new SemaphoreSlim(DecodeConcurrency, DecodeConcurrency);

        private static readonly object ByteCacheLock = new object();
        private static readonly Dictionary<string, LinkedListNode<(string Uri, byte[] Bytes)>> _byteCache = new();
        private static readonly LinkedList<(string Uri, byte[] Bytes)> _byteLru = new();
        private static long _byteCacheBytes;

        private static byte[]? ByteCacheGet(string uri)
        {
            lock (ByteCacheLock)
            {
                if (_byteCache.TryGetValue(uri, out LinkedListNode<(string Uri, byte[] Bytes)>? node))
                {
                    _byteLru.Remove(node);
                    _byteLru.AddFirst(node);
                    return node.Value.Bytes;
                }
            }
            return null;
        }

        private static void ByteCachePut(string uri, byte[] bytes)
        {
            if (bytes == null || bytes.Length == 0)
                return;
            lock (ByteCacheLock)
            {
                if (_byteCache.ContainsKey(uri))
                    return;
                LinkedListNode<(string Uri, byte[] Bytes)> node = new LinkedListNode<(string Uri, byte[] Bytes)>((uri, bytes));
                _byteLru.AddFirst(node);
                _byteCache[uri] = node;
                _byteCacheBytes += bytes.Length;
                while (_byteCacheBytes > MaxByteCacheBytes && _byteLru.Last != null)
                {
                    LinkedListNode<(string Uri, byte[] Bytes)> last = _byteLru.Last;
                    _byteLru.RemoveLast();
                    _byteCache.Remove(last.Value.Uri);
                    _byteCacheBytes -= last.Value.Bytes.Length;
                }
            }
        }

        private sealed class CacheItem
        {
            public string Key = null!;
            public BitmapSource Image = null!;
            public long SizeBytes;
        }

        private static BitmapSource? CacheGet(string key)
        {
            lock (CacheLock)
            {
                if (_cache.TryGetValue(key, out LinkedListNode<CacheItem>? node))
                {
                    _lru.Remove(node);
                    _lru.AddFirst(node);
                    return node.Value.Image;
                }
            }
            return null;
        }

        private static BitmapSource? CachePeek(string key)
        {
            lock (CacheLock)
            {
                return _cache.TryGetValue(key, out LinkedListNode<CacheItem>? node) ? node.Value.Image : null;
            }
        }

        private static BitmapSource? PeekLoaded(string uri, int decodeWidth) =>
            CachePeek(CacheKey(uri, decodeWidth))
            ?? CachePeek(CacheKey(uri, MaxDecodeWidth))
            ?? CachePeek(CacheKey(uri, FallbackDecodeWidth));

        private static void CachePut(string key, BitmapSource img, int generation)
        {
            if (img == null)
                return;
            lock (CacheLock)
            {
                if (generation != _cacheGeneration)
                    return;
                if (_cache.TryGetValue(key, out LinkedListNode<CacheItem>? existing))
                {
                    _lru.Remove(existing);
                    _cache.Remove(key);
                    _cacheBytes -= existing.Value.SizeBytes;
                }
                long sizeBytes = EstimateBytes(img);
                LinkedListNode<CacheItem> node = new LinkedListNode<CacheItem>(
                    new CacheItem
                    {
                        Key = key,
                        Image = img,
                        SizeBytes = sizeBytes,
                    }
                );
                _lru.AddFirst(node);
                _cache[key] = node;
                _cacheBytes += sizeBytes;
                while ((_cache.Count > MaxCacheEntries || _cacheBytes > MaxCacheBytes) && _lru.Last != null)
                {
                    LinkedListNode<CacheItem> last = _lru.Last;
                    _lru.RemoveLast();
                    _cache.Remove(last.Value.Key);
                    _cacheBytes -= last.Value.SizeBytes;
                }
            }
        }

        private static long EstimateBytes(BitmapSource image)
        {
            int bitsPerPixel = image.Format.BitsPerPixel;
            if (bitsPerPixel <= 0)
                bitsPerPixel = 32;
            return ((long)Math.Max(1, image.PixelWidth) * Math.Max(1, image.PixelHeight) * bitsPerPixel + 7) / 8;
        }

        public static void TrimCache(long targetBytes)
        {
            lock (CacheLock)
            {
                while (_cacheBytes > targetBytes && _lru.Last != null)
                {
                    LinkedListNode<CacheItem> last = _lru.Last;
                    _lru.RemoveLast();
                    _cache.Remove(last.Value.Key);
                    _cacheBytes -= last.Value.SizeBytes;
                }
            }
            lock (ByteCacheLock)
            {
                _byteCache.Clear();
                _byteLru.Clear();
                _byteCacheBytes = 0;
            }
        }

        public static void ClearCache()
        {
            lock (CacheLock)
            {
                _cacheGeneration++;
                _cache.Clear();
                _lru.Clear();
                _cacheBytes = 0;
            }
            lock (ByteCacheLock)
            {
                _byteCache.Clear();
                _byteLru.Clear();
                _byteCacheBytes = 0;
            }
        }

        internal static Task<BitmapSource?> LoadWebImageAsync(string uri, int decodeWidth = 0)
        {
            return GetOrDecodeAsync(uri, decodeWidth);
        }

        private static readonly ConcurrentDictionary<string, string> KeptPictures = new(StringComparer.Ordinal);

        internal static void Keep(string uri, string folderName) => KeptPictures[uri] = folderName;

        internal static async Task<bool> LoadKeptAsync(string uri, string folderName, int decodeWidth)
        {
            Keep(uri, folderName);
            return await GetOrDecodeAsync(uri, decodeWidth).ConfigureAwait(false) != null;
        }

        private static async Task<BitmapSource?> DecodeKeptAsync(string uri, string folderName, int decodeWidth)
        {
            byte[]? bytes = await DiskImageCache.ReadAsync(uri, folderName).ConfigureAwait(false);
            return bytes == null ? null : await DecodeBytesAsync(bytes, decodeWidth).ConfigureAwait(false);
        }

        private static Task<BitmapSource?> GetOrDecodeAsync(string uri, int decodeWidth)
        {
            string key = CacheKey(uri, decodeWidth);
            BitmapSource? cached = CacheGet(key);
            if (cached != null)
                return Task.FromResult<BitmapSource?>(cached);

            Task<BitmapSource?>? task;
            lock (InflightLock)
            {
                cached = CacheGet(key);
                if (cached != null)
                    return Task.FromResult<BitmapSource?>(cached);
                if (!_inflight.TryGetValue(key, out task))
                {
                    int generation;
                    lock (CacheLock)
                    {
                        generation = _cacheGeneration;
                    }
                    task = DecodeAsync(key, uri, decodeWidth, generation);
                    _inflight[key] = task;
                }
            }
            return task;
        }

        private static async Task<BitmapSource?> DecodeAsync(string key, string uri, int decodeWidth, int generation)
        {
            try
            {
                string? embedded = AppImage.EmbeddedAsset(uri);
                bool remote =
                    embedded == null
                    && (
                        uri.StartsWith("http://", StringComparison.OrdinalIgnoreCase)
                        || uri.StartsWith("https://", StringComparison.OrdinalIgnoreCase)
                    );
                if (!remote)
                {
                    BitmapSource? local = await DecodeLocalAsync(embedded ?? uri, decodeWidth).ConfigureAwait(false);
                    if (local != null)
                        CachePut(key, local, generation);
                    return local;
                }

                foreach (string candidate in AppImage.GetCandidates(uri, decodeWidth))
                {
                    byte[]? bytes = ByteCacheGet(candidate);
                    string? keptIn = bytes == null ? KeptPictures.GetValueOrDefault(candidate) : null;
                    if (keptIn != null && await DecodeKeptAsync(candidate, keptIn, decodeWidth).ConfigureAwait(false) is { } kept)
                    {
                        CachePut(key, kept, generation);
                        return kept;
                    }
                    if (bytes == null)
                    {
                        try
                        {
                            bytes = Platform.UsesPortableUi
                                ? await AppImage.DownloadBytesAsync(candidate).ConfigureAwait(false)
                                : await DownloadBytesAsync(candidate).ConfigureAwait(false);
                        }
                        catch (Exception ex) when (ex is HttpRequestException or OperationCanceledException or IOException)
                        {
                            App.Logger?.WriteWarning("DynamicRenderSystem::Decode", "Download failed for " + candidate + ": " + ex.Message);
                            continue;
                        }
                        if (bytes != null && bytes.Length > 0)
                            ByteCachePut(candidate, bytes);
                    }
                    if (bytes == null || bytes.Length == 0)
                        continue;
                    BitmapSource? result = await DecodeBytesAsync(bytes, decodeWidth).ConfigureAwait(false);
                    if (result == null)
                        continue;
                    CachePut(key, result, generation);
                    if (keptIn != null)
                        _ = DiskImageCache.SaveAsync(candidate, keptIn, bytes);
                    return result;
                }
                return null;
            }
            catch (Exception ex)
            {
                App.Logger?.WriteWarning("DynamicRenderSystem::Decode", "Lazy image failed for " + uri + ": " + ex.Message);
                return null;
            }
            finally
            {
                lock (InflightLock)
                {
                    _inflight.Remove(key);
                }
            }
        }

        private static async Task<BitmapSource?> DecodeBytesAsync(byte[] bytes, int decodeWidth)
        {
            await DecodeGate.WaitAsync().ConfigureAwait(false);
            try
            {
                return await Task.Run(
                        delegate
                        {
                            try
                            {
                                return SafeImaging.FromBytes(bytes, decodeWidth);
                            }
                            catch (Exception decodeEx)
                            {
                                App.Logger?.WriteWarning(
                                    "DynamicRenderSystem::Decode",
                                    "Decode failed: " + decodeEx.GetType().Name + " " + decodeEx.Message.Split('\n')[0]
                                );
                                return null;
                            }
                        }
                    )
                    .ConfigureAwait(false);
            }
            finally
            {
                DecodeGate.Release();
            }
        }

        private static async Task<BitmapSource?> DecodeLocalAsync(string uri, int decodeWidth)
        {
            await DecodeGate.WaitAsync().ConfigureAwait(false);
            try
            {
                return await Task.Run(
                        delegate
                        {
                            try
                            {
                                if (!Uri.TryCreate(uri, UriKind.Absolute, out Uri? parsed))
                                    return (BitmapSource?)null;

                                if (parsed.IsFile)
                                    return SafeImaging.FromFile(parsed.LocalPath, decodeWidth);

                                if (Voidstrap.Utility.Platform.IsWindows)
                                {
                                    BitmapImage bmp = new BitmapImage();
                                    bmp.BeginInit();
                                    bmp.CacheOption = BitmapCacheOption.OnLoad;
                                    bmp.CreateOptions = BitmapCreateOptions.IgnoreColorProfile;
                                    bmp.DecodePixelWidth = decodeWidth;
                                    bmp.UriSource = parsed;
                                    bmp.EndInit();
                                    return SafeImaging.Detach(bmp);
                                }

                                System.Windows.Resources.StreamResourceInfo info = System.Windows.Application.GetResourceStream(parsed);
                                if (info?.Stream == null)
                                    return (BitmapSource?)null;
                                using Stream resourceStream = info.Stream;
                                return SafeImaging.FromStream(resourceStream, decodeWidth);
                            }
                            catch (Exception decodeEx)
                            {
                                App.Logger?.WriteWarning(
                                    "DynamicRenderSystem::Decode",
                                    "Decode failed for " + uri + ": " + decodeEx.GetType().Name + " " + decodeEx.Message.Split('\n')[0]
                                );
                                return null;
                            }
                        }
                    )
                    .ConfigureAwait(false);
            }
            finally
            {
                DecodeGate.Release();
            }
        }

        private static async Task<byte[]?> DownloadBytesAsync(string uri)
        {
            using CancellationTokenSource cts = new CancellationTokenSource(TimeSpan.FromSeconds(20));
            using HttpRequestMessage request = new HttpRequestMessage(HttpMethod.Get, uri);
            using HttpResponseMessage response = await App
                .HttpClient.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, cts.Token)
                .ConfigureAwait(false);
            if (
                !response.IsSuccessStatusCode
                || response.Content.Headers.ContentLength is long contentLength && contentLength > MaxDownloadBytes
            )
                return null;
            await using Stream stream = await response.Content.ReadAsStreamAsync(cts.Token).ConfigureAwait(false);
            int capacity = response.Content.Headers.ContentLength is long length && length > 0 ? (int)length : 81920;
            using MemoryStream output = new MemoryStream(capacity);
            byte[] buffer = ArrayPool<byte>.Shared.Rent(81920);
            try
            {
                while (true)
                {
                    int read = await stream.ReadAsync(buffer.AsMemory(0, buffer.Length), cts.Token).ConfigureAwait(false);
                    if (read == 0)
                        break;
                    if (output.Length + read > MaxDownloadBytes)
                        return null;
                    output.Write(buffer, 0, read);
                }
                return output.ToArray();
            }
            finally
            {
                ArrayPool<byte>.Shared.Return(buffer);
            }
        }
    }
}
