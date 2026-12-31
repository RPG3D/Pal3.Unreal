using System.Numerics;
using PalUiFramework;

namespace Pal.UI.Frontend;

public enum Season { Spring, Summer, Autumn, Winter }

/// <summary>Clock for one launcher. A seed and elapsed seconds suffice to replay it without a renderer.</summary>
public sealed class QuyuanSky
{
    public const float DaySeconds = 96, SeasonFadeSeconds = 5;
    private readonly Random _random;
    private float _yearTimer, _weatherTimer, _phase, _change, _lightFrom, _lightTo;
    private bool _wet;
    private float _rainFrom, _rainTime;
    private int _queued;

    public Season Current { get; private set; }
    public Season Next => (Season)(((int)Current + 1) % 4);
    public float Blend { get; private set; }
    public float Night { get; private set; }
    public float Wetness { get; private set; }
    public bool Wet => _wet;
    public float Time { get; private set; }
    public bool Dark => Night >= .54f;
    public float Snow => Current == Season.Winter ? 1 - Blend : Next == Season.Winter ? Blend : 0;
    public float Twilight => 4 * Night * (1 - Night);

    public QuyuanSky(int seed)
    {
        _random = new Random(seed);
        Current = (Season)_random.Next(4);
        _yearTimer = 50 + _random.Next(26);
        _phase = (float)_random.NextDouble();
        _wet = _random.Next(5) < 2;
        Wetness = _rainFrom = _wet ? 1 : 0;
        _weatherTimer = 15 + _random.Next(16);
        Advance(0);
    }

    internal static float Ease(float t)
    {
        t = Math.Clamp(t, 0, 1);
        return t * t * (3 - 2 * t);
    }

    public void NextSeason()
    {
        if (_yearTimer > 0) _yearTimer = 0;
        else _queued = (_queued + 1) % 4;
    }

    public void ChangeWeather()
    {
        _rainFrom = Wetness;
        _rainTime = 0;
        _wet = !_wet;
        _weatherTimer = 18 + _random.Next(17);
    }

    public void ChangeLight()
    {
        bool toNight = _change > 0 ? _lightTo < .5f : !Dark;
        _lightFrom = _phase;
        _lightTo = toNight ? .76f : .26f;
        _change = 2.6f;
    }

    public void Advance(float delta)
    {
        if (!(delta >= 0 && delta <= 1)) throw new ArgumentOutOfRangeException(nameof(delta));
        Time = (Time + delta) % 4096;
        _yearTimer -= delta;
        if (_yearTimer <= -SeasonFadeSeconds)
        {
            Current = Next;
            if (_queued > 0) { _queued--; _yearTimer += SeasonFadeSeconds; }
            else _yearTimer += SeasonFadeSeconds + 54 + _random.Next(33);
        }
        Blend = Ease(-_yearTimer / SeasonFadeSeconds);

        if ((_weatherTimer -= delta) <= 0) ChangeWeather();
        _rainTime = Math.Min(_rainTime + delta, 4);
        Wetness = _rainFrom + ((_wet ? 1 : 0) - _rainFrom) * Ease(_rainTime / 4);

        if (_change > 0)
        {
            _change = Math.Max(0, _change - delta);
            _phase = _lightFrom + (_lightTo - _lightFrom) * Ease(1 - _change / 2.6f);
        }
        else _phase = (_phase + delta / DaySeconds) % 1;
        Night = Ease(.5f - MathF.Sin(_phase * 2 * MathF.PI) * 1.55f);
    }

    public Vector4 Tint
    {
        get
        {
            var light = Vector3.Lerp(Vector3.One, new Vector3(.22f, .31f, .43f), Night);
            var dusk = _phase < .25f || _phase > .75f ? new Vector3(.13f,.03f,.02f) : new Vector3(.23f,.025f,-.11f);
            light += Twilight * (1-Wetness) * dusk;
            light *= Vector3.Lerp(Vector3.One, new Vector3(.77f, .86f, .90f), Wetness);
            return new Vector4(light, 1);
        }
    }
}

/// <summary>Two stills during a seasonal dissolve and one reusable RGBA effects surface.</summary>
public sealed class InkBackdrop<T> : IDisposable where T : class
{
    private readonly LauncherPresenter _owner;
    private readonly Action<string,T?> _bind;
    private readonly Func<byte[],T> _load, _create;
    private readonly Action<T,byte[]> _update;
    private readonly Action<T> _release;
    private readonly bool _linear;
    private readonly QuyuanEffects _effects;
    private Season _season;
    private T? _incoming, _overlay;
    private float _elapsed;
    private bool _disposed;
    public T Background { get; private set; }

    public InkBackdrop(LauncherPresenter owner, Action<string,T?> bind, Func<byte[],T> load,
        Func<byte[],T> create, Action<T,byte[]> update, Action<T> release,
        bool bottomUp = false, bool linearTint = false)
    {
        _owner = owner;
        _bind = bind;
        _load = load;
        _create = create;
        _update = update;
        _release = release;
        _linear = linearTint;
        _season = owner.Sky?.Current ?? Season.Summer;
        Background = load(InkLauncher.ReadBackground(_season));
        _effects = new QuyuanEffects(bottomUp);
        _bind(InkLauncher.Background, Background);
        if (owner.Sky != null) Draw(owner.Sky);
    }

    public void Tick(float delta)
    {
        if (_disposed || _owner.Sky == null || _owner.Help != null) return;
        delta = Math.Clamp(delta, 0, .2f);
        _owner.Tick(delta);
        _elapsed += delta;
        if (_elapsed < 1f/24) return;
        _elapsed %= 1f/24;
        Draw(_owner.Sky);
    }

    private void Draw(QuyuanSky sky)
    {
        var page = _owner.Page;
        const string fade = "host_season_fade";
        if (_season != sky.Current)
        {
            var old = Background;
            Background = _incoming ?? _load(InkLauncher.ReadBackground(sky.Current));
            _incoming = null;
            _season = sky.Current;
            _bind(InkLauncher.Background, Background);
            page.Invalidate(InkLauncher.Background, UiChannel.Color);
            _bind(fade, null);
            _release(old);
        }
        if (sky.Blend > 0 && _incoming == null)
        {
            _incoming = _load(InkLauncher.ReadBackground(sky.Next));
            _bind(fade, _incoming);
            page.Invalidate(fade, UiChannel.Color);
        }
        var tint = sky.Tint;
        if (_linear) tint *= tint;
        page.Set(InkLauncher.Background, UiChannel.Color, new UiValue(tint));
        tint.W = sky.Blend;
        page.Set(fade, UiChannel.Color, new UiValue(tint));
        var pixels = _effects.Draw(sky);
        if (_overlay == null)
        {
            _overlay = _create(pixels);
            _bind("host_atmosphere", _overlay);
        }
        else _update(_overlay, pixels);
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        _release(Background);
        if (_incoming != null) _release(_incoming);
        if (_overlay != null) _release(_overlay);
    }
}
