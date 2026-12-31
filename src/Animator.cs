using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.Windows.Forms;

namespace SunDrive;

/// <summary>Lightweight 60fps UI-thread animation coordinator.
/// Automatically stops its timer when no animations or spinner loops are active
/// so idle CPU usage stays at 0%.</summary>
public static class Animator
{
    private sealed class Tween
    {
        public object Key;
        public float From;
        public float To;
        public double StartMs;
        public double DurationMs;
        public Func<float, float> Easing;
        public Action<float> OnUpdate;
        public Action OnComplete;
    }

    private static readonly Stopwatch Clock = Stopwatch.StartNew();
    private static readonly Dictionary<object, Tween> Tweens = new();
    private static readonly Dictionary<object, Action<double>> Loops = new();
    private static readonly List<object> DoneKeys = new();
    private static readonly List<Action> PendingCompletes = new();
    private static Timer _timer;

    public static double NowMs => Clock.Elapsed.TotalMilliseconds;

    public static float EaseOutCubic(float t)
    {
        t = Math.Clamp(t, 0f, 1f);
        float inv = 1f - t;
        return 1f - inv * inv * inv;
    }

    public static float EaseInOutCubic(float t)
    {
        t = Math.Clamp(t, 0f, 1f);
        return t < 0.5f ? 4f * t * t * t : 1f - MathF.Pow(-2f * t + 2f, 3f) / 2f;
    }

    public static float EaseOutQuart(float t)
    {
        t = Math.Clamp(t, 0f, 1f);
        float inv = 1f - t;
        return 1f - inv * inv * inv * inv;
    }

    public static float Lerp(float a, float b, float t) => a + (b - a) * t;

    public static Color LerpColor(Color a, Color b, float t)
    {
        t = Math.Clamp(t, 0f, 1f);
        return Color.FromArgb(
            (int)Math.Round(a.A + (b.A - a.A) * t),
            (int)Math.Round(a.R + (b.R - a.R) * t),
            (int)Math.Round(a.G + (b.G - a.G) * t),
            (int)Math.Round(a.B + (b.B - a.B) * t));
    }

    public static void Animate(
        object key,
        float from,
        float to,
        int durationMs,
        Action<float> onUpdate,
        Func<float, float> easing = null,
        Action onComplete = null)
    {
        if (key == null || onUpdate == null) return;
        if (durationMs <= 0 || MathF.Abs(to - from) < 0.0005f)
        {
            Tweens.Remove(key);
            onUpdate(to);
            onComplete?.Invoke();
            UpdateTimerState();
            return;
        }

        Tweens[key] = new Tween
        {
            Key = key,
            From = from,
            To = to,
            StartMs = NowMs,
            DurationMs = durationMs,
            Easing = easing ?? EaseOutCubic,
            OnUpdate = onUpdate,
            OnComplete = onComplete,
        };
        EnsureTimer();
    }

    public static void Cancel(object key)
    {
        if (key == null) return;
        Tweens.Remove(key);
        UpdateTimerState();
    }

    public static void SubscribeLoop(object key, Action<double> onTick)
    {
        if (key == null || onTick == null) return;
        Loops[key] = onTick;
        EnsureTimer();
    }

    public static void UnsubscribeLoop(object key)
    {
        if (key == null) return;
        Loops.Remove(key);
        UpdateTimerState();
    }

    private static void EnsureTimer()
    {
        if (_timer == null)
        {
            _timer = new Timer { Interval = 16 };
            _timer.Tick += OnTick;
        }
        if (!_timer.Enabled && (Tweens.Count > 0 || Loops.Count > 0))
            _timer.Start();
    }

    private static void UpdateTimerState()
    {
        if (_timer != null && _timer.Enabled && Tweens.Count == 0 && Loops.Count == 0)
            _timer.Stop();
    }

    private static void OnTick(object sender, EventArgs e)
    {
        double now = NowMs;
        DoneKeys.Clear();
        PendingCompletes.Clear();

        if (Tweens.Count > 0)
        {
            // Snapshot values so callbacks can safely start/cancel animations.
            var snapshot = new List<Tween>(Tweens.Values);
            foreach (var tw in snapshot)
            {
                if (!Tweens.TryGetValue(tw.Key, out var current) || !ReferenceEquals(current, tw))
                    continue;
                float raw = (float)((now - tw.StartMs) / tw.DurationMs);
                if (raw >= 1f)
                {
                    DoneKeys.Add(tw.Key);
                    tw.OnUpdate(tw.To);
                    if (tw.OnComplete != null) PendingCompletes.Add(tw.OnComplete);
                }
                else
                {
                    float eased = tw.Easing(Math.Clamp(raw, 0f, 1f));
                    tw.OnUpdate(Lerp(tw.From, tw.To, eased));
                }
            }
            foreach (var k in DoneKeys) Tweens.Remove(k);
            foreach (var cb in PendingCompletes) cb();
        }

        if (Loops.Count > 0)
        {
            var loops = new List<Action<double>>(Loops.Values);
            foreach (var loop in loops) loop(now);
        }

        UpdateTimerState();
    }
}
