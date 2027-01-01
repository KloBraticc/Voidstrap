using System.Buffers.Binary;
using System.ComponentModel;
using System.Reflection;
using System.Runtime.CompilerServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Documents;
using System.Windows.Media;

namespace Voidstrap.UI;

internal static partial class WindowsColorEmoji
{
    private const string LOG_IDENT = "WindowsColorEmoji";
    private const string FontFileName = "seguiemj.ttf";
    private const double OutlineEmSize = 100.0;
    private const int BaseGlyphRecordSize = 6;
    private const int LayerRecordSize = 4;
    private const int ColorRecordSize = 4;
    private const ushort ForegroundPaletteIndex = 0xFFFF;
    private const int VariationSelectorText = 0xFE0E;
    private const int VariationSelectorEmoji = 0xFE0F;
    private const int ZeroWidthJoiner = 0x200D;
    private const int KeycapCombiner = 0x20E3;

    private static readonly DependencyPropertyDescriptor? TextDescriptor = DependencyPropertyDescriptor.FromProperty(
        TextBlock.TextProperty,
        typeof(TextBlock)
    );

    private static readonly Func<UIElement, DrawingContext>? OpenContent = typeof(UIElement)
        .GetMethod("RenderOpen", BindingFlags.Instance | BindingFlags.NonPublic, Type.EmptyTypes)
        ?.CreateDelegate<Func<UIElement, DrawingContext>>();

    private static readonly Action<TextBlock, DrawingContext>? RenderText = typeof(TextBlock)
        .GetMethod("OnRender", BindingFlags.Instance | BindingFlags.NonPublic, [typeof(DrawingContext)])
        ?.CreateDelegate<Action<TextBlock, DrawingContext>>();

    private static readonly FieldInfo? ContentField = typeof(UIElement).GetField("_drawingContent", BindingFlags.Instance | BindingFlags.NonPublic);

    private static readonly ConditionalWeakTable<TextBlock, Tracker> Trackers = new();
    private static readonly ConditionalWeakTable<TextBlock, object> Hooked = new();
    private static readonly object Gate = new();
    private static readonly Dictionary<ushort, Layer[]?> LayerCache = new();
    private static readonly Dictionary<ushort, Brush> PaletteBrushes = new();
    private static readonly ConditionalWeakTable<ushort[], Layer[]?> SequenceCache = new();

    private static bool _installed;
    private static bool _loadAttempted;
    private static GlyphTypeface? _typeface;
    private static Dictionary<ushort, (int First, int Count)>? _baseGlyphs;
    private static byte[]? _layers;
    private static byte[]? _palette;

    private readonly record struct Layer(Geometry Geometry, Brush? Fill);

    private readonly record struct Emoji(int Offset, int Length, ushort[] Glyphs);

    private sealed class Tracker
    {
        public Tracker(TextBlock block) => Block = block;

        public readonly TextBlock Block;
        public readonly List<(Run Run, object Original)> Hidden = new();
        public List<(TextPointer Start, TextPointer End, ushort[] Glyphs)> Items = new();
        public bool Watching;
        public bool Hiding;
        public string? Snapshot;
        public object? Painted;

        public void Watch()
        {
            if (Watching)
                return;
            Watching = true;
            Block.LayoutUpdated += OnLayoutUpdated;
        }

        public void Unwatch()
        {
            if (!Watching)
                return;
            Watching = false;
            Block.LayoutUpdated -= OnLayoutUpdated;
        }

        private void OnLayoutUpdated(object? sender, EventArgs e)
        {
            if (Hiding || !Block.IsMeasureValid || !Block.IsArrangeValid)
                return;
            object? content = ContentField?.GetValue(Block);
            if (content == null || ReferenceEquals(content, Painted))
                return;
            if (!string.Equals(ContentText(Block), Snapshot, StringComparison.Ordinal) || IsHiddenDetached(this))
                Apply(Block);
            else
                Paint(this);
        }
    }

    public static void Install()
    {
        if (_installed || !Voidstrap.Utility.Platform.IsWindows)
            return;
        _installed = true;
        if (OpenContent == null || RenderText == null || ContentField == null)
        {
            App.Logger.WriteLine(LOG_IDENT, "Color emoji are off because this .NET version draws text differently");
            return;
        }
        EventManager.RegisterClassHandler(typeof(TextBlock), FrameworkElement.SizeChangedEvent, new SizeChangedEventHandler(OnSizeChanged));
    }

    private static void OnSizeChanged(object sender, SizeChangedEventArgs e)
    {
        if (sender is not TextBlock block)
            return;
        if (Trackers.TryGetValue(block, out Tracker? tracker))
        {
            if (!string.Equals(ContentText(block), tracker.Snapshot, StringComparison.Ordinal) || IsHiddenDetached(tracker))
                Apply(block);
            return;
        }
        if (!Hooked.TryGetValue(block, out _))
        {
            Hooked.Add(block, Hooked);
            block.Loaded += OnLoaded;
            block.Unloaded += OnUnloaded;
        }
        Track(block);
    }

    private static void OnLoaded(object sender, RoutedEventArgs e)
    {
        if (sender is TextBlock block && !Trackers.TryGetValue(block, out _))
            Track(block);
    }

    private static void Track(TextBlock block)
    {
        Trackers.Add(block, new Tracker(block));
        TextDescriptor?.AddValueChanged(block, OnTextChanged);
        Apply(block);
    }

    private static void OnUnloaded(object sender, RoutedEventArgs e)
    {
        if (sender is not TextBlock block || !Trackers.TryGetValue(block, out Tracker? tracker))
            return;
        TextDescriptor?.RemoveValueChanged(block, OnTextChanged);
        Clear(block, tracker);
        Trackers.Remove(block);
    }

    private static void OnTextChanged(object? sender, EventArgs e)
    {
        if (sender is TextBlock block && Trackers.TryGetValue(block, out Tracker? tracker) && !tracker.Hiding)
            Apply(block);
    }

    private static void Apply(TextBlock block)
    {
        if (!Trackers.TryGetValue(block, out Tracker? tracker))
            return;
        string text = ContentText(block);
        tracker.Snapshot = text;
        if (!MayContainEmoji(text) || !EnsureFont() || !Scan(text).Any())
        {
            Clear(block, tracker);
            return;
        }
        tracker.Items = Hide(block, tracker);
        if (tracker.Items.Count == 0)
            Clear(block, tracker);
    }

    private static void Clear(TextBlock block, Tracker tracker)
    {
        tracker.Unwatch();
        tracker.Items = new();
        tracker.Painted = null;
        Restore(block, tracker);
    }

    private static List<(TextPointer Start, TextPointer End, ushort[] Glyphs)> Hide(TextBlock block, Tracker tracker)
    {
        Restore(block, tracker);
        block.InvalidateMeasure();
        List<(TextPointer Start, TextPointer End, ushort[] Glyphs)> found = FindEmoji(block);
        List<(TextPointer Start, TextPointer End, ushort[] Glyphs)> hidden = new(found.Count);
        Dictionary<Run, TextEffectCollection> effects = new();
        TextPointer content = block.ContentStart;
        foreach ((TextPointer start, TextPointer end, ushort[] glyphs) item in found)
        {
            if (item.start.Parent is not Run run || !ReferenceEquals(item.end.Parent, run))
                continue;
            int position = content.GetOffsetToPosition(item.start);
            int count = item.start.GetOffsetToPosition(item.end);
            if (!effects.TryGetValue(run, out TextEffectCollection? collection))
            {
                collection = new TextEffectCollection();
                effects.Add(run, collection);
            }
            collection.Add(new TextEffect { PositionStart = position, PositionCount = count, Foreground = Brushes.Transparent });
            hidden.Add(item);
        }
        tracker.Hiding = true;
        try
        {
            foreach ((Run run, TextEffectCollection collection) in effects)
            {
                tracker.Hidden.Add((run, run.ReadLocalValue(TextElement.TextEffectsProperty)));
                run.TextEffects = collection;
            }
        }
        finally
        {
            tracker.Hiding = false;
        }
        if (effects.Count > 0)
        {
            tracker.Watch();
            Refresh(block);
        }
        return hidden;
    }

    private static void Restore(TextBlock block, Tracker tracker)
    {
        if (tracker.Hidden.Count == 0)
            return;
        tracker.Hiding = true;
        try
        {
            foreach ((Run run, object original) in tracker.Hidden)
            {
                if (!run.ContentStart.IsInSameDocument(block.ContentStart))
                    continue;
                if (original == DependencyProperty.UnsetValue)
                    run.ClearValue(TextElement.TextEffectsProperty);
                else
                    run.SetValue(TextElement.TextEffectsProperty, original);
            }
        }
        finally
        {
            tracker.Hiding = false;
            tracker.Hidden.Clear();
        }
        Refresh(block);
    }

    private static void Refresh(TextBlock block)
    {
        block.InvalidateMeasure();
        block.InvalidateArrange();
        block.InvalidateVisual();
    }

    private static bool IsHiddenDetached(Tracker tracker)
    {
        foreach ((Run run, _) in tracker.Hidden)
        {
            if (!run.ContentStart.IsInSameDocument(tracker.Block.ContentStart))
                return true;
        }
        return false;
    }

    private static string ContentText(TextBlock block)
    {
        string text = block.Text;
        if (text.Length > 0 || !LogicalTreeHelper.GetChildren(block).OfType<TextElement>().Any())
            return text;
        StringBuilder builder = new();
        AppendText(builder, block.Inlines);
        return builder.ToString();
    }

    private static void AppendText(StringBuilder builder, InlineCollection inlines)
    {
        foreach (Inline inline in inlines)
        {
            if (inline is Run run)
                builder.Append(run.Text);
            else if (inline is Span span)
                AppendText(builder, span.Inlines);
            else
                builder.Append('\n');
        }
    }

    private static bool MayContainEmoji(string? text)
    {
        if (string.IsNullOrEmpty(text))
            return false;
        foreach (char c in text)
        {
            if (char.IsHighSurrogate(c) || (c >= 0x2190 && c <= 0x2BFF) || c == VariationSelectorEmoji)
                return true;
        }
        return false;
    }

    private static List<(TextPointer Start, TextPointer End, ushort[] Glyphs)> FindEmoji(TextBlock block)
    {
        List<(TextPointer, TextPointer, ushort[])> result = new();
        TextPointer? pointer = block.ContentStart;
        while (pointer != null)
        {
            if (pointer.GetPointerContext(LogicalDirection.Forward) == TextPointerContext.Text)
            {
                string run = pointer.GetTextInRun(LogicalDirection.Forward);
                foreach (Emoji emoji in Scan(run))
                {
                    TextPointer? start = pointer.GetPositionAtOffset(emoji.Offset);
                    TextPointer? end = pointer.GetPositionAtOffset(emoji.Offset + emoji.Length);
                    if (start != null && end != null)
                        result.Add((start, end, emoji.Glyphs));
                }
            }
            pointer = pointer.GetNextContextPosition(LogicalDirection.Forward);
        }
        return result;
    }

    private static IEnumerable<Emoji> Scan(string text)
    {
        List<int> codePoints = new();
        int index = 0;
        while (index < text.Length)
        {
            int start = index;
            int first = PeekRune(text, index, out int firstLength);
            if (first < 0)
            {
                index++;
                continue;
            }
            index += firstLength;
            codePoints.Clear();
            codePoints.Add(first);
            bool presentation = false;
            bool sequence = false;
            if (IsRegionalIndicator(first))
            {
                int pair = PeekRune(text, index, out int pairLength);
                if (IsRegionalIndicator(pair))
                {
                    codePoints.Add(pair);
                    index += pairLength;
                }
                sequence = true;
            }
            while (index < text.Length)
            {
                int value = PeekRune(text, index, out int valueLength);
                if (value == VariationSelectorEmoji || value == VariationSelectorText)
                {
                    presentation |= value == VariationSelectorEmoji;
                    index += valueLength;
                    continue;
                }
                if (IsSkinTone(value) || value == KeycapCombiner || IsTag(value))
                {
                    codePoints.Add(value);
                    index += valueLength;
                    sequence = true;
                    continue;
                }
                if (value == ZeroWidthJoiner)
                {
                    int joined = PeekRune(text, index + valueLength, out int joinedLength);
                    if (joined < 0)
                        break;
                    codePoints.Add(value);
                    codePoints.Add(joined);
                    index += valueLength + joinedLength;
                    sequence = true;
                    continue;
                }
                break;
            }
            if (!sequence && !IsEmojiCodePoint(first, presentation))
                continue;
            ushort[]? glyphs = Shape(codePoints);
            if (glyphs != null)
                yield return new Emoji(start, index - start, glyphs);
        }
    }

    private static int PeekRune(string text, int index, out int length)
    {
        length = 0;
        if (index >= text.Length || Rune.DecodeFromUtf16(text.AsSpan(index), out Rune rune, out length) != System.Buffers.OperationStatus.Done)
            return -1;
        return rune.Value;
    }

    private static bool IsSkinTone(int value) => value is >= 0x1F3FB and <= 0x1F3FF;

    private static bool IsRegionalIndicator(int value) => value is >= 0x1F1E6 and <= 0x1F1FF;

    private static bool IsTag(int value) => value is >= 0xE0020 and <= 0xE007F;

    private static bool IsEmojiCodePoint(int value, bool presentation)
    {
        if (value >= 0x1F000)
            return true;
        if (value is >= 0x2600 and <= 0x27BF or >= 0x2B00 and <= 0x2BFF)
            return true;
        return presentation && value >= 0xA9;
    }

    private static bool EnsureFont()
    {
        lock (Gate)
        {
            if (_loadAttempted)
                return _typeface != null;
            _loadAttempted = true;
            try
            {
                string path = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Fonts), FontFileName);
                if (!File.Exists(path))
                    return false;
                using FileStream stream = File.OpenRead(path);
                Dictionary<string, (long Offset, int Length)> tables = ReadTableDirectory(stream);
                if (
                    !tables.TryGetValue("COLR", out (long Offset, int Length) colr)
                    || !tables.TryGetValue("CPAL", out (long Offset, int Length) cpal)
                    || !LoadLayers(stream, colr.Offset, colr.Length)
                    || !LoadPalette(stream, cpal.Offset, cpal.Length)
                )
                    return false;
                if (tables.TryGetValue("GSUB", out (long Offset, int Length) gsub))
                    ParseGsub(ReadBytes(stream, gsub.Offset, gsub.Length));
                _typeface = new GlyphTypeface(new Uri(path));
                return true;
            }
            catch (Exception ex)
            {
                App.Logger.WriteWarning(LOG_IDENT, "Color emoji font could not be loaded: " + ex.Message);
                _baseGlyphs = null;
                _layers = null;
                _palette = null;
                return false;
            }
        }
    }

    private static Dictionary<string, (long Offset, int Length)> ReadTableDirectory(FileStream stream)
    {
        int count = U16(ReadBytes(stream, 0, 12), 4);
        byte[] directory = ReadBytes(stream, 12, count * 16);
        Dictionary<string, (long, int)> tables = new(count);
        for (int i = 0; i < count; i++)
        {
            ReadOnlySpan<byte> record = directory.AsSpan(i * 16, 16);
            tables[Encoding.ASCII.GetString(record[..4])] = (
                BinaryPrimitives.ReadUInt32BigEndian(record[8..]),
                (int)BinaryPrimitives.ReadUInt32BigEndian(record[12..])
            );
        }
        return tables;
    }

    private static byte[] ReadBytes(FileStream stream, long offset, int count)
    {
        byte[] bytes = new byte[count];
        stream.Position = offset;
        stream.ReadExactly(bytes);
        return bytes;
    }

    private static bool LoadLayers(FileStream stream, long table, int length)
    {
        byte[] header = ReadBytes(stream, table, 14);
        int baseCount = U16(header, 2);
        uint baseOffset = BinaryPrimitives.ReadUInt32BigEndian(header.AsSpan(4));
        uint layerOffset = BinaryPrimitives.ReadUInt32BigEndian(header.AsSpan(8));
        int layerCount = U16(header, 12);
        if (
            baseCount == 0
            || baseOffset + baseCount * BaseGlyphRecordSize > length
            || layerOffset + layerCount * LayerRecordSize > length
        )
            return false;
        byte[] records = ReadBytes(stream, table + baseOffset, baseCount * BaseGlyphRecordSize);
        Dictionary<ushort, (int, int)> bases = new(baseCount);
        for (int i = 0; i < records.Length; i += BaseGlyphRecordSize)
            bases[U16(records, i)] = (U16(records, i + 2), U16(records, i + 4));
        _layers = ReadBytes(stream, table + layerOffset, layerCount * LayerRecordSize);
        _baseGlyphs = bases;
        return true;
    }

    private static bool LoadPalette(FileStream stream, long table, int length)
    {
        byte[] header = ReadBytes(stream, table, 14);
        int entries = U16(header, 2);
        uint colorOffset = BinaryPrimitives.ReadUInt32BigEndian(header.AsSpan(8));
        int firstIndex = U16(header, 12);
        if (colorOffset + (firstIndex + entries) * ColorRecordSize > length)
            return false;
        _palette = ReadBytes(stream, table + colorOffset + firstIndex * ColorRecordSize, entries * ColorRecordSize);
        return true;
    }

    private static Brush? PaletteBrush(byte[] palette, ushort index)
    {
        int offset = index * ColorRecordSize;
        if (index == ForegroundPaletteIndex || offset >= palette.Length)
            return null;
        if (PaletteBrushes.TryGetValue(index, out Brush? cached))
            return cached;
        SolidColorBrush brush = new(Color.FromArgb(palette[offset + 3], palette[offset + 2], palette[offset + 1], palette[offset]));
        brush.Freeze();
        PaletteBrushes[index] = brush;
        return brush;
    }

    private static Layer[]? GetLayers(ushort glyph)
    {
        lock (Gate)
        {
            if (LayerCache.TryGetValue(glyph, out Layer[]? cached))
                return cached;
            Layer[]? built = null;
            try
            {
                if (_typeface != null && _baseGlyphs != null && _layers != null && _palette != null && _baseGlyphs.TryGetValue(glyph, out var range))
                {
                    built = new Layer[range.Count];
                    for (int i = 0; i < range.Count; i++)
                    {
                        int record = (range.First + i) * LayerRecordSize;
                        Geometry geometry = _typeface.GetGlyphOutline(U16(_layers, record), OutlineEmSize, OutlineEmSize);
                        geometry.Freeze();
                        built[i] = new Layer(geometry, PaletteBrush(_palette, U16(_layers, record + 2)));
                    }
                }
            }
            catch (Exception ex)
            {
                App.Logger.WriteWarning(LOG_IDENT, "Color emoji glyph could not be built: " + ex.Message);
                built = null;
            }
            LayerCache[glyph] = built;
            return built;
        }
    }

    private static Layer[]? GetLayers(ushort[] glyphs)
    {
        if (glyphs.Length == 1)
            return GetLayers(glyphs[0]);
        lock (Gate)
        {
            if (SequenceCache.TryGetValue(glyphs, out Layer[]? cached))
                return cached;
        }
        List<Layer> combined = new();
        double advance = 0;
        foreach (ushort glyph in glyphs)
        {
            Layer[]? layers = GetLayers(glyph);
            if (layers == null || _typeface == null)
            {
                combined.Clear();
                break;
            }
            TranslateTransform shift = new TranslateTransform(advance, 0);
            shift.Freeze();
            foreach (Layer layer in layers)
            {
                Geometry moved = layer.Geometry.Clone();
                moved.Transform = shift;
                moved.Freeze();
                combined.Add(new Layer(moved, layer.Fill));
            }
            advance += _typeface.AdvanceWidths.TryGetValue(glyph, out double width) ? width * OutlineEmSize : OutlineEmSize;
        }
        Layer[]? built = combined.Count == 0 ? null : combined.ToArray();
        lock (Gate)
            SequenceCache.AddOrUpdate(glyphs, built);
        return built;
    }

    private static void Paint(Tracker tracker)
    {
        if (OpenContent == null || RenderText == null || ContentField == null)
            return;
        using (DrawingContext context = OpenContent(tracker.Block))
        {
            RenderText(tracker.Block, context);
            Draw(context, tracker.Block, tracker.Items);
        }
        tracker.Painted = ContentField.GetValue(tracker.Block);
    }

    private static void Draw(DrawingContext dc, TextBlock block, List<(TextPointer Start, TextPointer End, ushort[] Glyphs)> items)
    {
        Brush foreground = block.Foreground ?? Brushes.White;
        double scale = block.FontSize / OutlineEmSize;
        double mirror = block.FlowDirection == FlowDirection.RightToLeft ? -1.0 : 1.0;
        dc.PushClip(new RectangleGeometry(new Rect(block.RenderSize)));
        foreach ((TextPointer start, TextPointer end, ushort[] glyphs) in items)
        {
            Layer[]? layers = GetLayers(glyphs);
            if (layers == null || layers.Length == 0)
                continue;
            Rect from = start.GetCharacterRect(LogicalDirection.Forward);
            Rect to = end.GetCharacterRect(LogicalDirection.Backward);
            if (from.IsEmpty || to.IsEmpty)
                continue;
            bool sameLine = Math.Abs(to.Y - from.Y) < 0.5;
            double width = sameLine ? Math.Abs(to.X - from.X) : block.FontSize;
            if (width < 0.5)
                continue;
            Rect bounds = Rect.Empty;
            foreach (Layer layer in layers)
                bounds.Union(layer.Geometry.Bounds);
            if (bounds.IsEmpty)
                continue;
            double fit = Math.Min(scale, width / Math.Max(bounds.Width, 1.0));
            double centerX = (sameLine ? Math.Min(from.X, to.X) : from.X) + width / 2.0;
            double centerY = from.Y + from.Height / 2.0;
            dc.PushTransform(new MatrixTransform(
                fit * mirror,
                0,
                0,
                fit,
                centerX - (bounds.X + bounds.Width / 2.0) * fit * mirror,
                centerY - (bounds.Y + bounds.Height / 2.0) * fit
            ));
            foreach (Layer layer in layers)
                dc.DrawGeometry(layer.Fill ?? foreground, null, layer.Geometry);
            dc.Pop();
        }
        dc.Pop();
    }
}
