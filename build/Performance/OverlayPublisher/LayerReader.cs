using System;
using System.IO.MemoryMappedFiles;
using System.Threading;

namespace Voidstrap.Performance;

internal sealed class LayerReader : IDisposable
{
    private const long SlotSize = 4096L * 4096 * 4;
    private readonly MemoryMappedFile _file;
    private readonly MemoryMappedViewAccessor _view;
    private readonly bool _regions;
    private readonly int _header;
    private byte[] _texture = [];
    private uint _uploaded;
    private int _width;
    private int _height;
    private (int X, int Y, int Width, int Height) _bounds;

    public LayerReader(string path)
    {
        _file = MemoryMappedFile.CreateFromFile(path, System.IO.FileMode.Open, null, 0, MemoryMappedFileAccess.ReadWrite);
        _view = _file.CreateViewAccessor();
        _regions = _view.ReadUInt32(4) == 2;
        _header = _regions ? 160 : 64;
    }

    public uint Sequence => _view.ReadUInt32(8);

    public bool Visible => _view.ReadUInt32(24) != 0;

    public byte[] Texture => _texture;

    public (int X, int Y, int Width, int Height) Bounds => _bounds;

    public void SetGameSize(int width, int height)
    {
        _view.Write(48, (uint)width);
        _view.Write(52, (uint)height);
    }

    public bool Update()
    {
        uint sequence = Sequence;
        if (sequence == _uploaded || sequence == 0)
            return false;
        Thread.MemoryBarrier();
        int slot = _regions ? (int)(sequence & 1) : (int)_view.ReadUInt32(12);
        int width = (int)_view.ReadUInt32(_regions ? 96 + slot * 48 : 16);
        int height = (int)_view.ReadUInt32(_regions ? 100 + slot * 48 : 20);
        bool fresh = width != _width || height != _height;
        if (fresh)
        {
            _texture = new byte[width * height * 4];
            (_width, _height) = (width, height);
        }
        (int X, int Y, int Width, int Height) bounds = _regions ? ReadRegion(64 + slot * 48) : (0, 0, width, height);
        (int X, int Y, int Width, int Height) area = !_regions || fresh || sequence != _uploaded + 1
            ? Join(fresh ? bounds : _bounds, bounds)
            : ReadRegion(80 + slot * 48);
        for (int y = area.Y; y < area.Y + area.Height; y++)
        {
            int start = (y * width + area.X) * 4;
            _view.ReadArray(_header + slot * SlotSize + start, _texture, start, area.Width * 4);
        }
        if (Sequence != sequence)
        {
            _uploaded = sequence - 1;
            return false;
        }
        _bounds = bounds;
        _uploaded = sequence;
        return true;
    }

    public byte[] ReadSlot()
    {
        byte[] slot = new byte[_width * _height * 4];
        int index = _regions ? (int)(_uploaded & 1) : (int)_view.ReadUInt32(12);
        _view.ReadArray(_header + index * SlotSize, slot, 0, slot.Length);
        return slot;
    }

    public void Dispose()
    {
        _view.Dispose();
        _file.Dispose();
    }

    private (int X, int Y, int Width, int Height) ReadRegion(int offset) =>
        ((int)_view.ReadUInt32(offset), (int)_view.ReadUInt32(offset + 4), (int)_view.ReadUInt32(offset + 8), (int)_view.ReadUInt32(offset + 12));

    private static (int X, int Y, int Width, int Height) Join(
        (int X, int Y, int Width, int Height) first,
        (int X, int Y, int Width, int Height) second
    )
    {
        if (first.Width == 0 || first.Height == 0)
            return second;
        if (second.Width == 0 || second.Height == 0)
            return first;
        int left = Math.Min(first.X, second.X);
        int top = Math.Min(first.Y, second.Y);
        return (
            left,
            top,
            Math.Max(first.X + first.Width, second.X + second.Width) - left,
            Math.Max(first.Y + first.Height, second.Y + second.Height) - top
        );
    }
}
