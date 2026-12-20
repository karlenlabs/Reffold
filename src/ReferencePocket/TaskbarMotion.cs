using System;
using System.Windows.Media.Animation;

namespace ReferencePocket;

internal readonly record struct TaskbarFrame(double Hover, double Press, double Badge, double Check, double Lift, bool MotionAllowed);

internal sealed class TaskbarMotion
{
    private static readonly KeySpline EaseOut = new(0.23, 1, 0.32, 1);
    private const double ConfirmDuration = 250;
    private static readonly double NoConfirmation = double.NegativeInfinity;
    private readonly Transition _hover = new();
    private readonly Transition _press = new();
    private readonly Transition _badge = new();
    private double _confirmStarted = NoConfirmation;
    private bool _confirmed;
    private bool _motionAllowed;

    public void Update(double now, bool hovered, bool pressed, bool hasFeedback, bool saved, bool animate, bool restartConfirmation = false)
    {
        _motionAllowed = animate;
        _hover.Target(hovered, now, animate ? (hovered ? 175 : 135) : 0);
        _press.Target(pressed, now, animate ? (pressed ? 100 : 150) : 0);
        _badge.Target(hasFeedback, now, animate ? (hasFeedback ? 150 : 135) : 0);

        var confirmed = hasFeedback && saved;
        if (!animate || !confirmed) _confirmStarted = NoConfirmation;
        else if (!_confirmed || restartConfirmation) _confirmStarted = now;
        _confirmed = confirmed;
    }

    public void ResetPointer(double now)
    {
        _hover.Target(false, now, 0);
        _press.Target(false, now, 0);
    }

    public TaskbarFrame Frame(double now)
    {
        var sinceSave = now - _confirmStarted;
        var lift = sinceSave < 80 ? Ease(sinceSave / 80) : 1 - Ease((sinceSave - 80) / (ConfirmDuration - 80));
        var check = Ease((sinceSave - 30) / 175);
        return new(_hover.At(now), _press.At(now), _badge.At(now), check, lift, _motionAllowed);
    }

    public bool IsMoving(double now) => _hover.IsMoving(now) || _press.IsMoving(now) || _badge.IsMoving(now) || now - _confirmStarted < ConfirmDuration;

    private static double Ease(double progress) => EaseOut.GetSplineProgress(Math.Clamp(progress, 0, 1));

    private sealed class Transition
    {
        private double _from;
        private double _target;
        private double _started;
        private double _duration;

        public double At(double now) => IsMoving(now) ? _from + (_target - _from) * Ease((now - _started) / _duration) : _target;

        public bool IsMoving(double now) => _duration > 0 && now - _started < _duration;

        public void Target(bool enabled, double now, double duration)
        {
            var value = enabled ? 1.0 : 0.0;
            if (value == _target && duration > 0) return;
            _from = At(now);
            _target = value;
            _started = now;
            _duration = _from == value ? 0 : duration;
        }
    }
}
