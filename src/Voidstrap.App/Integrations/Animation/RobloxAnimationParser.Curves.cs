using System.Buffers.Binary;

namespace Voidstrap.Integrations.Animation;

public static partial class RobloxAnimationParser
{
    private const int CurveHeaderSize = 8;

    private const int CurveKeySize = 14;

    private const double TicksPerSecond = 2400.0;

    private const double SamplesPerSecond = 30.0;

    private const int MaxSamples = 1800;

    private const byte ConstantCurve = 0;

    private const byte CubicCurve = 2;

    private static readonly string[] RotationOrders = ["XYZ", "XZY", "YZX", "YXZ", "ZXY", "ZYX"];

    private readonly record struct CurveKey(double Time, byte Mode, double Value, double LeftSlope, double RightSlope);

    private sealed class CurvePart
    {
        public Dictionary<char, CurveKey[]> Position { get; } = [];

        public Dictionary<char, CurveKey[]> Rotation { get; } = [];

        public string RotationOrder { get; set; } = RotationOrders[0];
    }

    private static AnimationData? BuildCurves(
        Dictionary<int, string> classNameByReferent,
        Dictionary<int, string> nameByRef,
        Dictionary<int, byte[]> curveByRef,
        Dictionary<int, uint> rotationOrderByRef,
        Dictionary<int, int> parentByRef
    )
    {
        Dictionary<string, CurvePart> parts = new(StringComparer.Ordinal);
        foreach ((int referent, byte[] data) in curveByRef)
        {
            CurveKey[] keys = ReadCurve(data);
            if (keys.Length == 0)
                continue;
            if (classNameByReferent.GetValueOrDefault(referent) != "FloatCurve")
                throw new NotSupportedException("the animation uses quaternion curves");
            if (
                !nameByRef.TryGetValue(referent, out string? axis)
                || axis is not ("X" or "Y" or "Z")
                || !parentByRef.TryGetValue(referent, out int group)
                || !parentByRef.TryGetValue(group, out int owner)
                || !nameByRef.TryGetValue(owner, out string? partName)
                || partName.Length == 0
            )
                continue;
            string? kind = classNameByReferent.GetValueOrDefault(group);
            if (kind is not ("Vector3Curve" or "EulerRotationCurve"))
                continue;
            if (!parts.TryGetValue(partName, out CurvePart? part))
                parts[partName] = part = new CurvePart();
            if (kind == "Vector3Curve")
            {
                part.Position[axis[0]] = keys;
                continue;
            }
            part.Rotation[axis[0]] = keys;
            if (rotationOrderByRef.TryGetValue(group, out uint order) && order < RotationOrders.Length)
                part.RotationOrder = RotationOrders[order];
        }
        if (parts.Count == 0)
            return null;
        double length = parts.Values.SelectMany(static part => part.Position.Values.Concat(part.Rotation.Values)).Max(static keys => keys[^1].Time);
        int steps = (int)Math.Clamp(Math.Ceiling(length * SamplesPerSecond), 0, MaxSamples);
        AnimationData animation = new() { IsR15 = DetectR15([.. parts.Keys]), Length = length };
        for (int i = 0; i <= steps; i++)
        {
            double time = steps == 0 ? 0 : length * i / steps;
            AnimKeyframe frame = new() { Time = time };
            foreach ((string name, CurvePart part) in parts)
                frame.Poses[name] = PoseAt(part, time);
            animation.Keyframes.Add(frame);
        }
        return animation;
    }

    private static RobloxCFrame PoseAt(CurvePart part, double time)
    {
        RobloxCFrame pose = RobloxCFrame.FromPosition(ValueAt(part.Position, 'X', time), ValueAt(part.Position, 'Y', time), ValueAt(part.Position, 'Z', time));
        foreach (char axis in part.RotationOrder)
        {
            double angle = ValueAt(part.Rotation, axis, time);
            pose *= RobloxCFrame.Angles(axis == 'X' ? angle : 0, axis == 'Y' ? angle : 0, axis == 'Z' ? angle : 0);
        }
        return pose;
    }

    private static double ValueAt(Dictionary<char, CurveKey[]> curves, char axis, double time)
    {
        if (!curves.TryGetValue(axis, out CurveKey[]? keys))
            return 0;
        int low = 0;
        int high = keys.Length;
        while (low < high)
        {
            int middle = (low + high) / 2;
            if (keys[middle].Time <= time)
                low = middle + 1;
            else
                high = middle;
        }
        if (low == 0)
            return keys[0].Value;
        CurveKey from = keys[low - 1];
        if (low == keys.Length || from.Mode == ConstantCurve)
            return from.Value;
        CurveKey to = keys[low];
        double span = to.Time - from.Time;
        double t = (time - from.Time) / span;
        if (from.Mode != CubicCurve)
            return from.Value + (to.Value - from.Value) * t;
        double t2 = t * t;
        double t3 = t2 * t;
        return (2 * t3 - 3 * t2 + 1) * from.Value + (t3 - 2 * t2 + t) * span * from.RightSlope + (3 * t2 - 2 * t3) * to.Value + (t3 - t2) * span * to.LeftSlope;
    }

    private static CurveKey[] ReadCurve(byte[] data)
    {
        if (data.Length < CurveHeaderSize)
            return [];
        uint count = BinaryPrimitives.ReadUInt32LittleEndian(data.AsSpan(4));
        if (count == 0)
            return [];
        if (data.Length != CurveHeaderSize * 2 + (long)count * (CurveKeySize + 4))
            throw new NotSupportedException("the animation curve has an unknown layout");
        CurveKey[] keys = new CurveKey[count];
        int times = CurveHeaderSize * 2 + (int)count * CurveKeySize;
        for (int i = 0; i < keys.Length; i++)
        {
            ReadOnlySpan<byte> key = data.AsSpan(CurveHeaderSize + i * CurveKeySize, CurveKeySize);
            keys[i] = new CurveKey(
                BinaryPrimitives.ReadUInt32LittleEndian(data.AsSpan(times + i * 4)) / TicksPerSecond,
                key[0],
                Finite(BinaryPrimitives.ReadSingleLittleEndian(key[2..])),
                Finite(BinaryPrimitives.ReadSingleLittleEndian(key[6..])),
                Finite(BinaryPrimitives.ReadSingleLittleEndian(key[10..]))
            );
        }
        Array.Sort(keys, static (a, b) => a.Time.CompareTo(b.Time));
        return keys;
    }

    private static double Finite(float value) => float.IsFinite(value) ? value : 0;
}
