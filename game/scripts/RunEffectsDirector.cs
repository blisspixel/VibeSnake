using Godot;
using VibeSnake.Rules;

namespace VibeSnake.Game;

internal readonly record struct RunEffectParticle(
    Vector2 Position,
    Vector2 Velocity,
    Color Color,
    float Size,
    float LifeSeconds,
    float MaximumLifeSeconds);

internal readonly record struct RunEffectRing(
    Vector2 Center,
    Color Color,
    float StartRadius,
    float EndRadius,
    float LifeSeconds,
    float MaximumLifeSeconds);

internal readonly record struct RunEffectPopup(
    Vector2 Position,
    string Text,
    Color Color,
    float LifeSeconds,
    float MaximumLifeSeconds);

internal readonly record struct RunWrapFlash(
    GridPoint ExitCell,
    GridPoint EntryCell,
    Color Color,
    float LifeSeconds,
    float MaximumLifeSeconds);

internal readonly record struct RunWakeCell(
    GridPoint Cell,
    float LifeSeconds,
    float MaximumLifeSeconds);

/// <summary>
/// Presentation-only juice director for live runs. Manages bounded particles,
/// board-only damped camera shake, controller haptics, shockwave rings,
/// edge-wrap portal chevrons, vacated-tail energy wake, swallow-pulse waves,
/// floating numeric popups, and death impact markers without touching rules state.
/// </summary>
internal sealed class RunEffectsDirector
{
    private const float MaximumShakeAmplitudePixels = 7.0f;
    private const float ShakeDecayRate = 11.0f;
    private const float SwallowPulseDurationSeconds = 0.28f;
    private const float WakeLifetimeSeconds = 0.42f;
    private const float WrapFlashLifetimeSeconds = 0.26f;

    private readonly List<RunEffectParticle> _particles = new(VisualHierarchyPolicy.Budget.MaximumSimultaneousParticles);
    private readonly List<RunEffectRing> _rings = new(8);
    private readonly List<RunEffectPopup> _popups = new(VisualHierarchyPolicy.Budget.MaximumSimultaneousPopups);
    private readonly List<RunWrapFlash> _wrapFlashes = new(4);
    private readonly List<RunWakeCell> _wakeCells = new(16);

    private float _shakeAmplitude;
    private float _shakePhase;
    private float _swallowPulseProgress = 1.0f;
    private bool _swallowPulseActive;
    private uint _rngState = 0x51A4E001U;

    public GridPoint? DeathImpactCell { get; private set; }

    public Vector2 BoardShakeOffset { get; private set; }

    public bool IsSwallowPulseActive => _swallowPulseActive;

    public float SwallowPulseProgress => _swallowPulseProgress;

    public IReadOnlyList<RunEffectParticle> Particles => _particles;

    public IReadOnlyList<RunEffectRing> Rings => _rings;

    public IReadOnlyList<RunEffectPopup> Popups => _popups;

    public IReadOnlyList<RunWrapFlash> WrapFlashes => _wrapFlashes;

    public IReadOnlyList<RunWakeCell> WakeCells => _wakeCells;

    public bool HasActiveVisuals =>
        _particles.Count > 0
        || _rings.Count > 0
        || _popups.Count > 0
        || _wrapFlashes.Count > 0
        || _wakeCells.Count > 0
        || _shakeAmplitude > 0.001f
        || _swallowPulseActive;

    public void Reset()
    {
        _particles.Clear();
        _rings.Clear();
        _popups.Clear();
        _wrapFlashes.Clear();
        _wakeCells.Clear();
        _shakeAmplitude = 0.0f;
        _shakePhase = 0.0f;
        BoardShakeOffset = Vector2.Zero;
        _swallowPulseProgress = 1.0f;
        _swallowPulseActive = false;
        DeathImpactCell = null;
    }

    public void Update(float deltaSeconds, AccessibilityPresentationPolicy accessibility)
    {
        if (deltaSeconds <= 0.0f || !float.IsFinite(deltaSeconds))
        {
            return;
        }

        var dt = Math.Min(deltaSeconds, 0.05f);

        if (accessibility.ReducedMotion || accessibility.FlashFree || accessibility.EffectiveScreenShake <= 0.0f)
        {
            _shakeAmplitude = 0.0f;
            BoardShakeOffset = Vector2.Zero;
        }
        else if (_shakeAmplitude > 0.001f)
        {
            _shakePhase += dt * 52.0f;
            _shakeAmplitude = MathF.Max(0.0f, _shakeAmplitude - (dt * ShakeDecayRate * _shakeAmplitude) - (dt * 0.15f));
            var pixels = MathF.Min(VisualHierarchyPolicy.Budget.MaximumScreenShakeStrength, _shakeAmplitude)
                / VisualHierarchyPolicy.Budget.MaximumScreenShakeStrength
                * MaximumShakeAmplitudePixels
                * accessibility.EffectiveScreenShake;
            BoardShakeOffset = new Vector2(
                MathF.Sin(_shakePhase * 1.37f) * pixels,
                MathF.Cos(_shakePhase * 1.91f) * pixels * 0.78f);
        }
        else
        {
            BoardShakeOffset = Vector2.Zero;
        }

        if (_swallowPulseActive)
        {
            if (accessibility.ReducedMotion)
            {
                _swallowPulseActive = false;
                _swallowPulseProgress = 1.0f;
            }
            else
            {
                _swallowPulseProgress += dt / SwallowPulseDurationSeconds;
                if (_swallowPulseProgress >= 1.0f)
                {
                    _swallowPulseProgress = 1.0f;
                    _swallowPulseActive = false;
                }
            }
        }

        for (var i = _particles.Count - 1; i >= 0; i--)
        {
            var particle = _particles[i];
            var remaining = particle.LifeSeconds - dt;
            if (remaining <= 0.0f)
            {
                _particles.RemoveAt(i);
                continue;
            }

            var dampedVelocity = particle.Velocity * MathF.Max(0.0f, 1.0f - (dt * 4.5f));
            _particles[i] = particle with
            {
                Position = particle.Position + (particle.Velocity * dt),
                Velocity = dampedVelocity,
                LifeSeconds = remaining,
            };
        }

        for (var i = _rings.Count - 1; i >= 0; i--)
        {
            var ring = _rings[i];
            var remaining = ring.LifeSeconds - dt;
            if (remaining <= 0.0f)
            {
                _rings.RemoveAt(i);
                continue;
            }

            _rings[i] = ring with { LifeSeconds = remaining };
        }

        for (var i = _popups.Count - 1; i >= 0; i--)
        {
            var popup = _popups[i];
            var remaining = popup.LifeSeconds - dt;
            if (remaining <= 0.0f)
            {
                _popups.RemoveAt(i);
                continue;
            }

            var rise = accessibility.ReducedMotion ? 0.0f : 26.0f * dt;
            _popups[i] = popup with
            {
                Position = popup.Position - new Vector2(0.0f, rise),
                LifeSeconds = remaining,
            };
        }

        for (var i = _wrapFlashes.Count - 1; i >= 0; i--)
        {
            var flash = _wrapFlashes[i];
            var remaining = flash.LifeSeconds - dt;
            if (remaining <= 0.0f)
            {
                _wrapFlashes.RemoveAt(i);
                continue;
            }

            _wrapFlashes[i] = flash with { LifeSeconds = remaining };
        }

        for (var i = _wakeCells.Count - 1; i >= 0; i--)
        {
            var wake = _wakeCells[i];
            var remaining = wake.LifeSeconds - dt;
            if (remaining <= 0.0f)
            {
                _wakeCells.RemoveAt(i);
                continue;
            }

            _wakeCells[i] = wake with { LifeSeconds = remaining };
        }
    }

    public void ObserveStep(
        RunSnapshot before,
        RunSnapshot after,
        IReadOnlyList<RunEventDetail> orderedEvents,
        VibeLevel vibeLevel,
        AccessibilityPresentationPolicy accessibility,
        ShellPalette palette,
        bool muted,
        float cellSize,
        float hudHeight)
    {
        var effectiveBudget = VibeLevelDirector.ResolveEffectiveBudget(
            vibeLevel,
            accessibility,
            muted,
            lowParticle: false);

        // Record vacated tail cell for a visible receding energy wake.
        if (before.Body.Count > 0
            && after.Body.Count > 0
            && before.Body[0] != after.Body[0]
            && effectiveBudget.TrailCellBudget > 0)
        {
            _wakeCells.Add(new RunWakeCell(before.Body[0], WakeLifetimeSeconds, WakeLifetimeSeconds));
            var maxWake = Math.Min(16, effectiveBudget.TrailCellBudget + 2);
            while (_wakeCells.Count > maxWake)
            {
                _wakeCells.RemoveAt(0);
            }
        }

        var allowMotion = !accessibility.ReducedMotion && !accessibility.FlashFree;
        var particleCap = Math.Min(
            VisualHierarchyPolicy.Budget.MaximumSimultaneousParticles,
            effectiveBudget.ParticleBudget);
        var perEventCap = Math.Min(
            VisualHierarchyPolicy.Budget.MaximumParticlesPerEvent,
            particleCap);
        var scoreDelta = Math.Max(0, after.Score - before.Score);

        foreach (var detail in orderedEvents)
        {
            var cell = detail.Position ?? after.Head;
            var center = CellCenter(cell, cellSize, hudHeight);
            switch (detail.Kind)
            {
                case RunEventKind.AteFood:
                    if (!accessibility.ReducedMotion)
                    {
                        _swallowPulseActive = true;
                        _swallowPulseProgress = 0.0f;
                    }

                    if (allowMotion && perEventCap > 0)
                    {
                        var burstCount = Math.Min(perEventCap, 8 + Math.Min(after.ComboCount, 10));
                        SpawnBurst(center, GameplayPresentation.FoodColor, burstCount, 75.0f, 165.0f, 0.34f, particleCap);
                        SpawnRing(center, palette.GoldText, 6.0f, 22.0f + Math.Min(after.ComboCount * 1.5f, 14.0f), 0.24f);
                    }

                    if (scoreDelta > 0)
                    {
                        SpawnPopup(
                            center + new Vector2(0.0f, -8.0f),
                            after.ComboCount >= 3 ? $"+{scoreDelta}  {after.ComboMultiplier:0.#}X" : $"+{scoreDelta}",
                            after.ComboCount >= 3 ? palette.GoldText : palette.PrimaryText,
                            0.62f);
                    }

                    TriggerShake(0.11f, accessibility);
                    TriggerHaptics(0.18f, 0.0f, 0.055f, accessibility);
                    break;

                case RunEventKind.NearMiss:
                    if (allowMotion && perEventCap > 0)
                    {
                        SpawnBurst(center, palette.AccentText, Math.Min(perEventCap, 7), 60.0f, 130.0f, 0.26f, particleCap);
                        SpawnRing(center, palette.AccentText, 5.0f, 18.0f, 0.20f);
                    }

                    if (detail.Value is > 0)
                    {
                        SpawnPopup(center + new Vector2(0.0f, -10.0f), $"+{detail.Value.Value}", palette.AccentText, 0.50f);
                    }

                    TriggerHaptics(0.14f, 0.0f, 0.045f, accessibility);
                    break;

                case RunEventKind.PowerCollected:
                case RunEventKind.PowerActivated:
                    if (detail.Power is { } power)
                    {
                        var powerColor = PowerPresentation.SignalColor(power);
                        if (allowMotion && perEventCap > 0)
                        {
                            SpawnBurst(center, powerColor, Math.Min(perEventCap, 14), 80.0f, 185.0f, 0.42f, particleCap);
                            SpawnRing(center, powerColor, 7.0f, 30.0f, 0.30f);
                        }

                        TriggerShake(0.16f, accessibility);
                        TriggerHaptics(0.28f, 0.14f, 0.08f, accessibility);
                    }
                    break;

                case RunEventKind.CollisionPrevented:
                    var shieldColor = detail.Power is { } savePower
                        ? PowerPresentation.SignalColor(savePower)
                        : palette.GoldText;
                    if (allowMotion && perEventCap > 0)
                    {
                        SpawnBurst(center, shieldColor, Math.Min(perEventCap, 24), 100.0f, 230.0f, 0.50f, particleCap);
                        SpawnRing(center, shieldColor, 8.0f, 44.0f, 0.36f);
                    }

                    TriggerShake(0.32f, accessibility);
                    TriggerHaptics(0.42f, 0.55f, 0.14f, accessibility);
                    break;

                case RunEventKind.Wrapped:
                    if (allowMotion)
                    {
                        _wrapFlashes.Add(new RunWrapFlash(
                            before.Head,
                            after.Head,
                            palette.AccentText,
                            WrapFlashLifetimeSeconds,
                            WrapFlashLifetimeSeconds));
                        while (_wrapFlashes.Count > 4)
                        {
                            _wrapFlashes.RemoveAt(0);
                        }
                    }
                    break;

                case RunEventKind.Died:
                    DeathImpactCell = detail.Position ?? after.Head;
                    if (allowMotion && perEventCap > 0)
                    {
                        SpawnBurst(center, palette.WarningText, Math.Min(perEventCap, 26), 85.0f, 220.0f, 0.55f, particleCap);
                        SpawnRing(center, palette.WarningText, 6.0f, 40.0f, 0.38f);
                    }

                    TriggerShake(0.35f, accessibility);
                    TriggerHaptics(0.55f, 0.72f, 0.22f, accessibility);
                    break;
            }
        }
    }

    private void SpawnBurst(
        Vector2 center,
        Color baseColor,
        int count,
        float minSpeed,
        float maxSpeed,
        float lifeSeconds,
        int totalCap)
    {
        if (count <= 0 || totalCap <= 0)
        {
            return;
        }

        for (var i = 0; i < count; i++)
        {
            if (_particles.Count >= totalCap)
            {
                _particles.RemoveAt(0);
            }

            var angle = NextUnitFloat() * MathF.Tau;
            var speed = minSpeed + (NextUnitFloat() * (maxSpeed - minSpeed));
            var velocity = new Vector2(MathF.Cos(angle) * speed, MathF.Sin(angle) * speed);
            var size = 2.0f + (NextUnitFloat() * 2.5f);
            var life = lifeSeconds * (0.75f + (NextUnitFloat() * 0.45f));
            _particles.Add(new RunEffectParticle(center, velocity, baseColor, size, life, life));
        }
    }

    private void SpawnRing(
        Vector2 center,
        Color color,
        float startRadius,
        float endRadius,
        float lifeSeconds)
    {
        if (_rings.Count >= 8)
        {
            _rings.RemoveAt(0);
        }

        _rings.Add(new RunEffectRing(center, color, startRadius, endRadius, lifeSeconds, lifeSeconds));
    }

    private void SpawnPopup(Vector2 position, string text, Color color, float lifeSeconds)
    {
        while (_popups.Count >= VisualHierarchyPolicy.Budget.MaximumSimultaneousPopups)
        {
            _popups.RemoveAt(0);
        }

        _popups.Add(new RunEffectPopup(position, text, color, lifeSeconds, lifeSeconds));
    }

    private void TriggerShake(float normalizedStrength, AccessibilityPresentationPolicy accessibility)
    {
        if (accessibility.ReducedMotion || accessibility.FlashFree || accessibility.EffectiveScreenShake <= 0.0f)
        {
            return;
        }

        _shakeAmplitude = MathF.Min(
            VisualHierarchyPolicy.Budget.MaximumScreenShakeStrength,
            MathF.Max(_shakeAmplitude, normalizedStrength));
    }

    private static void TriggerHaptics(
        float weakMagnitude,
        float strongMagnitude,
        float durationSeconds,
        AccessibilityPresentationPolicy accessibility)
    {
        if (accessibility.ReducedMotion)
        {
            return;
        }

        var joypads = Input.GetConnectedJoypads();
        if (joypads.Count == 0)
        {
            return;
        }

        Input.StartJoyVibration(joypads[0], weakMagnitude, strongMagnitude, durationSeconds);
    }

    private static Vector2 CellCenter(GridPoint cell, float cellSize, float hudHeight) =>
        new(
            (cell.X * cellSize) + (cellSize * 0.5f),
            hudHeight + (cell.Y * cellSize) + (cellSize * 0.5f));

    private float NextUnitFloat()
    {
        var x = _rngState;
        x ^= x << 13;
        x ^= x >> 17;
        x ^= x << 5;
        _rngState = x;
        return (x & 0x00FFFFFFU) / 16_777_216.0f;
    }
}
