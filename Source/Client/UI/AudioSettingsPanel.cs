using System;
using System.Linq;
using Godot;
using QuemMuge.Client.Audio;

namespace QuemMuge.Client.UI;

/// <summary>
/// Definições pessoais de som: microfone, Sempre ligado / Pressionar para falar, tecla de
/// falar, ganho, corte de ruído, volumes e teste do microfone (medidor + ouvir-se a si próprio).
/// </summary>
public partial class AudioSettingsPanel : PanelContainer
{
    private readonly VoiceChat _voice;
    private readonly AudioPrefs _prefs;
    private MicMeter _meter;
    private Button _keyButton;
    private Label _micInfo;
    private bool _waitingKey;

    public event Action Closed;

    public AudioSettingsPanel(VoiceChat voice, AudioPrefs prefs)
    {
        _voice = voice;
        _prefs = prefs;
    }

    public override void _Ready()
    {
        SetAnchorsPreset(LayoutPreset.Center);
        CustomMinimumSize = new Vector2(760, 0);
        var sb = new StyleBoxFlat { BgColor = new Color(0.12f, 0.13f, 0.12f, 0.97f) };
        sb.SetCornerRadiusAll(8);
        sb.SetContentMarginAll(18);
        AddThemeStyleboxOverride("panel", sb);

        var row = new HBoxContainer();
        row.AddThemeConstantOverride("separation", 24);
        AddChild(row);
        var col = new VBoxContainer { SizeFlagsHorizontal = SizeFlags.ExpandFill };
        col.AddThemeConstantOverride("separation", 8);
        row.AddChild(col);

        col.AddChild(Title("Som e microfone"));

        // Microfone.
        var dev = new OptionButton();
        var devices = GodotMicSource.Devices();
        dev.AddItem("Predefinido do Windows");
        foreach (var d in devices.Where(d => d != "Default")) dev.AddItem(d);
        for (int i = 0; i < dev.ItemCount; i++) if (dev.GetItemText(i) == _prefs.InputDevice) dev.Select(i);
        dev.ItemSelected += i => { _prefs.InputDevice = i == 0 ? "" : dev.GetItemText((int)i); Apply(); _voice.RestartMic(); };
        col.AddChild(Field("Microfone", dev));

        // Modo.
        var mode = new OptionButton();
        mode.AddItem("Sempre ligado");
        mode.AddItem("Pressionar para falar");
        mode.Select((int)_prefs.Mode);
        mode.ItemSelected += i => { _prefs.Mode = (MicMode)(int)i; Apply(); };
        col.AddChild(Field("Modo do microfone", mode));

        _keyButton = new Button { Text = InputSetup.KeyName((Key)_prefs.TalkKey) };
        _keyButton.Pressed += () => { _waitingKey = true; _keyButton.Text = "Prime uma tecla…"; };
        col.AddChild(Field("Tecla de falar", _keyButton));

        col.AddChild(Slider("Ganho do microfone", 0.1, 8, 0.1, _prefs.MicGain, v => _prefs.MicGain = v, v => $"×{v:0.0}"));
        col.AddChild(Slider("Corte de ruído", 0, 0.1, 0.002, _prefs.NoiseGate, v => _prefs.NoiseGate = v, v => v <= 0 ? "desligado" : $"{v:0.000}"));
        col.AddChild(Slider("Volume das vozes", 0, 1.5, 0.05, _prefs.VoiceVolume, v => _prefs.VoiceVolume = v, v => $"{v * 100:0}%"));
        col.AddChild(Slider("Volume dos sons dos animais", 0, 1.5, 0.05, _prefs.EffectsVolume, v => _prefs.EffectsVolume = v, v => $"{v * 100:0}%"));

        var loop = new CheckBox { Text = "Ouvir o meu microfone (teste)" };
        loop.Toggled += on => { if (on) _voice.Loopback = true; else _voice.StopLoopback(); };
        col.AddChild(loop);

        _micInfo = new Label { AutowrapMode = TextServer.AutowrapMode.WordSmart, CustomMinimumSize = new Vector2(520, 0) };
        _micInfo.AddThemeColorOverride("font_color", new Color(0.8f, 0.8f, 0.75f));
        col.AddChild(_micInfo);

        var close = new Button { Text = "Fechar", SizeFlagsHorizontal = SizeFlags.ShrinkEnd };
        close.Pressed += Close;
        col.AddChild(close);

        var meterCol = new VBoxContainer();
        meterCol.AddChild(new Label { Text = "Teste", HorizontalAlignment = HorizontalAlignment.Center });
        _meter = new MicMeter();
        meterCol.AddChild(_meter);
        row.AddChild(meterCol);

        _voice.EnsureMic();
    }

    private void Apply() => _voice.ApplyPrefs(_prefs);

    private void Close()
    {
        _voice.StopLoopback();
        Apply();
        Closed?.Invoke();
        QueueFree();
    }

    public override void _Input(InputEvent e)
    {
        if (!_waitingKey || e is not InputEventKey k || !k.Pressed) return;
        GetViewport().SetInputAsHandled();
        _waitingKey = false;
        if (k.PhysicalKeycode != Key.Escape) _prefs.TalkKey = (long)k.PhysicalKeycode;
        _keyButton.Text = InputSetup.KeyName((Key)_prefs.TalkKey);
        Apply();
    }

    public override void _Process(double delta)
    {
        _meter.Level = _voice.MeterLevel;
        _meter.Live = _voice.MicLive;
        _meter.Threshold = AudioLevelThreshold;
        string src = _voice.Mic == null ? "Microfone desligado." : _voice.MicError ?? $"A usar: {_voice.Mic.Description}.";
        _micInfo.Text = src + " A linha branca no medidor é o nível mínimo que conta nos desafios de som. " +
                        (_prefs.Mode == MicMode.PushToTalk ? $"Mantém {InputSetup.KeyName((Key)_prefs.TalkKey)} premida para falar (nos desafios o microfone abre sozinho)." : "");
    }

    /// <summary>Nível mínimo dos desafios na escala do medidor (pode ser definido pela sala).</summary>
    public float AudioLevelThreshold { get; set; } = QuemMuge.Shared.Audio.AudioLevel.ToMeter(0.03f);

    private static Label Title(string t)
    {
        var l = new Label { Text = t };
        l.AddThemeFontSizeOverride("font_size", 24);
        l.AddThemeColorOverride("font_color", new Color(1f, 0.85f, 0.45f));
        return l;
    }

    private static Control Field(string label, Control c)
    {
        var h = new HBoxContainer();
        h.AddChild(new Label { Text = label, CustomMinimumSize = new Vector2(250, 0) });
        c.SizeFlagsHorizontal = SizeFlags.ExpandFill;
        h.AddChild(c);
        return h;
    }

    private Control Slider(string label, double min, double max, double step, float value, Action<float> set, Func<float, string> fmt)
    {
        var s = new HSlider { MinValue = min, MaxValue = max, Step = step, Value = value, SizeFlagsHorizontal = SizeFlags.ExpandFill, CustomMinimumSize = new Vector2(240, 0) };
        var v = new Label { Text = fmt(value), CustomMinimumSize = new Vector2(80, 0) };
        s.ValueChanged += x => { set((float)x); v.Text = fmt((float)x); Apply(); };
        var h = new HBoxContainer();
        h.AddChild(new Label { Text = label, CustomMinimumSize = new Vector2(250, 0) });
        h.AddChild(s);
        h.AddChild(v);
        return h;
    }
}
