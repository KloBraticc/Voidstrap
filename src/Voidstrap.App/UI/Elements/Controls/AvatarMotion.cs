using System.Numerics;
using System.Windows.Media.Media3D;

namespace Voidstrap.UI.Elements.Controls;

internal sealed class AvatarMotion
{
    private const double DefaultPitch = 6.0;

    private const double MinZoom = 0.3;

    private const double MaxZoom = 1.5;

    private const double FieldOfView = 30.0;

    private const double SpinSpeed = 14.0;

    private const double SpinEase = 0.45;

    private const double FollowEase = 0.035;

    private const double FlingEase = 0.38;

    private const double FlingFloor = 25.0;

    private const double FlingLimit = 720.0;

    private const double ResumeDelay = 2.5;

    private readonly Lock _gate = new();

    private double _yaw = 180.0;

    private double _yawTarget = 180.0;

    private double _pitch = DefaultPitch;

    private double _pitchTarget = DefaultPitch;

    private double _zoom = 1.0;

    private double _zoomTarget = 1.0;

    private Vector3D _pan;

    private Vector3D _panTarget;

    private double _velocity;

    private double _fling;

    private double _spin;

    private double _rest = ResumeDelay;

    private bool _held;

    private bool _autoRotate = true;

    public bool AutoRotate
    {
        get
        {
            lock (_gate)
                return _autoRotate;
        }
        set
        {
            lock (_gate)
            {
                _autoRotate = value;
                _rest = ResumeDelay;
            }
        }
    }

    public bool Moving
    {
        get
        {
            lock (_gate)
                return _autoRotate || Math.Abs(_spin) > 0.05 || Steered;
        }
    }

    // Whether the view follows the user instead of turning slowly by itself
    public bool Steered
    {
        get
        {
            lock (_gate)
                return _held
                    || _fling != 0.0
                    || Math.Abs(_yawTarget - _yaw) > 0.02
                    || Math.Abs(_pitchTarget - _pitch) > 0.02
                    || Math.Abs(_zoomTarget - _zoom) > 0.0005
                    || (_panTarget - _pan).Length > 0.0005;
        }
    }

    public void Place(double yaw)
    {
        lock (_gate)
        {
            Aim(yaw);
            _yaw = _yawTarget;
            _pitch = _pitchTarget;
            _zoom = _zoomTarget;
            _pan = _panTarget;
            _spin = 0.0;
            _rest = ResumeDelay;
        }
    }

    public void Recenter(double yaw)
    {
        lock (_gate)
        {
            Aim(yaw);
            _rest = 0.0;
        }
    }

    public void Hold()
    {
        lock (_gate)
        {
            _held = true;
            _fling = 0.0;
            _spin = 0.0;
            _velocity = 0.0;
        }
    }

    public void Release()
    {
        lock (_gate)
        {
            if (!_held)
                return;
            _held = false;
            _rest = 0.0;
            _fling = Math.Abs(_velocity) > FlingFloor ? Math.Clamp(_velocity, -FlingLimit, FlingLimit) : 0.0;
        }
    }

    public void Turn(double yaw, double pitch)
    {
        lock (_gate)
        {
            _yawTarget += yaw;
            _pitchTarget += pitch;
        }
    }

    public void Shift(double right, double up, double height, AvatarScene scene)
    {
        lock (_gate)
        {
            double step = Radius(scene) * 2.4 * _zoomTarget / Math.Max(height, 1.0);
            double yaw = _yawTarget * Math.PI / 180.0;
            _panTarget += new Vector3D(Math.Cos(yaw), 0, -Math.Sin(yaw)) * (right * step) + new Vector3D(0, up * step, 0);
        }
    }

    public void Zoom(double factor)
    {
        lock (_gate)
        {
            _zoomTarget = Math.Clamp(_zoomTarget * factor, MinZoom, MaxZoom);
            _rest = 0.0;
        }
    }

    public AvatarCamera Advance(double elapsed, AvatarScene scene, double aspect, bool backdrop)
    {
        lock (_gate)
        {
            _pitchTarget = Math.Clamp(_pitchTarget, backdrop ? -18.0 : -35.0, backdrop ? 28.0 : 60.0);
            double maxPan = Radius(scene) * 1.4;
            if (_panTarget.Length > maxPan)
                _panTarget *= maxPan / _panTarget.Length;
            double before = _yaw;
            double follow = Ease(elapsed, FollowEase);
            _yaw += (_yawTarget - _yaw) * follow;
            _pitch += (_pitchTarget - _pitch) * follow;
            _zoom += (_zoomTarget - _zoom) * follow;
            _pan += (_panTarget - _pan) * follow;
            if (_held)
            {
                if (elapsed > 0.0)
                    _velocity += ((_yaw - before) / elapsed - _velocity) * Ease(elapsed, FollowEase);
            }
            else
            {
                double turn = (_fling + _spin) * elapsed;
                _yaw += turn;
                _yawTarget += turn;
                _fling *= 1.0 - Ease(elapsed, FlingEase);
                if (Math.Abs(_fling) < 1.0)
                    _fling = 0.0;
                _spin += ((_autoRotate && _rest >= ResumeDelay ? SpinSpeed : 0.0) - _spin) * Ease(elapsed, SpinEase);
                _rest += elapsed;
            }
            double whole = Math.Floor(_yaw / 360.0) * 360.0;
            _yaw -= whole;
            _yawTarget -= whole;
            return View(scene, aspect, _yaw, _pitch, _zoom, _pan);
        }
    }

    public static AvatarCamera Rest(AvatarScene scene, double aspect) => View(scene, aspect, scene.Yaw, DefaultPitch, 1.0, default);

    private void Aim(double yaw)
    {
        _yawTarget = yaw + Math.Round((_yaw - yaw) / 360.0) * 360.0;
        _pitchTarget = DefaultPitch;
        _zoomTarget = 1.0;
        _panTarget = default;
        _fling = 0.0;
    }

    private static double Ease(double elapsed, double time) => 1.0 - Math.Exp(-elapsed / time);

    private static double Radius(AvatarScene scene)
    {
        Rect3D bounds = scene.Bounds;
        return Math.Max(0.5 * Math.Sqrt(bounds.SizeX * bounds.SizeX + bounds.SizeY * bounds.SizeY + bounds.SizeZ * bounds.SizeZ), 0.01);
    }

    private static AvatarCamera View(AvatarScene scene, double aspect, double yaw, double pitch, double zoom, Vector3D pan)
    {
        Rect3D bounds = scene.Bounds;
        double tanX = Math.Tan(FieldOfView * Math.PI / 360.0);
        double halfWidth = Math.Max(0.5 * Math.Sqrt(bounds.SizeX * bounds.SizeX + bounds.SizeZ * bounds.SizeZ), 0.01);
        double halfHeight = Math.Max(0.5 * bounds.SizeY, 0.01);
        double distance = (Math.Max(halfHeight / (tanX * aspect), halfWidth / tanX) * 1.12 + halfWidth) * zoom;
        yaw *= Math.PI / 180.0;
        pitch *= Math.PI / 180.0;
        Vector3D offset = new(Math.Sin(yaw) * Math.Cos(pitch) * distance, Math.Sin(pitch) * distance, Math.Cos(yaw) * Math.Cos(pitch) * distance);
        Point3D position = new Point3D(bounds.X + bounds.SizeX / 2, bounds.Y + bounds.SizeY / 2, bounds.Z + bounds.SizeZ / 2) + pan + offset;
        return new AvatarCamera(
            new Vector3((float)position.X, (float)position.Y, (float)position.Z),
            new Vector3((float)-offset.X, (float)-offset.Y, (float)-offset.Z),
            (float)FieldOfView
        );
    }
}
