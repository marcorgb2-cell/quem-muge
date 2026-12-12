using System;
using System.Linq;
using Godot;
using QuemMuge.Client.Audio;
using QuemMuge.Client.Net;

namespace QuemMuge.Client.UI;

/// <summary>Separadores do painel de definições pessoais.</summary>
public enum SettingsTab { Som = 0, Jogadores = 1, Graficos = 2, Controlos = 3 }

/// <summary>
/// Definições pessoais (só neste PC, não mudam nada para os outros):
/// som e microfone (com teste), volume de cada jogador, gráficos e controlos.
/// Tudo é aplicado logo; guarda-se no perfil ao fechar.
/// </summary>
public partial class SettingsPanel : PanelContainer
{
    private readonly VoiceChat _voice;
    private readonly AudioPrefs _audio;
    private readonly GraphicsPrefs _gfx;
    private readonly GameClient _client;
    private readonly SettingsTab _startTab;
    private MicMeter _meter;
    private Button _keyButton;
    private Label _micInfo;
    private CheckBox _loop;
    private VBoxContainer _players;
    private bool _waitingKey;
    private string _playersKey = "";

    public event Action Closed;

    /// <summary>Nível mínimo dos desafios na escala do medidor (a sala pode mudá-lo).</summary>
    public float AudioLevelThreshold { get; set; } = QuemMuge.Shared.Audio.AudioLevel.ToMeter(0.03f);

    public SettingsPanel(VoiceChat voice, Profile profile, GameClient client, SettingsTab startTab = SettingsTab.Som)
    {
        _voice = voice;
        _audio = profile.Audio;
        _gfx = profile.Graphics;
        _client = client;
        _startTab = startTab;
    }

    public override void _Ready()
    {
        CustomMinimumSize = new Vector2(860, 560);
        AddThemeStyleboxOverride("panel", UiTheme.Box(new Color(0.08f, 0.1f, 0.09f, 0.98f), UiTheme.Gold, 10, 16));
        var root = new VBoxContainer();
        root.AddThemeConstantOverride("separation", 10);
        AddChild(root);

        var head = new HBoxContainer();
        head.AddChild(UiTheme.Title("Definições pessoais", 26));
        head.AddChild(new Control { SizeFlagsHorizontal = SizeFlags.ExpandFill });
        var note = UiTheme.Hint("Só mudam o jogo neste PC.");
        note.AutowrapMode = TextServer.AutowrapMode.Off;
        note.SizeFlagsVertical = SizeFlags.ShrinkCenter;
        head.AddChild(note);
        root.AddChild(head);

        var tabs = new TabContainer { SizeFlagsVertical = SizeFlags.ExpandFill };
        root.AddChild(tabs);
        tabs.AddChild(Page("Som e microfone", BuildSound()));
        tabs.AddChild(Page("Volume dos jogadores", BuildPlayers()));
        tabs.AddChild(Page("Gráficos", BuildGraphics()));
        tabs.AddChild(Page("Controlos", BuildControls()));
        tabs.CurrentTab = (int)_startTab;
        tabs.TabChanged += t => { if (t != (int)SettingsTab.Som && _loop.ButtonPressed) _loop.ButtonPressed = false; };

        var close = new Button { Text = "Fechar", SizeFlagsHorizontal = SizeFlags.ShrinkEnd, CustomMinimumSize = new Vector2(140, 0) };
        close.Pressed += Close;
        root.AddChild(close);

        _voice.EnsureMic();
        if (_client != null) _client.RoomChanged += RefreshPlayers;
        RefreshPlayers();
    }

    public override void _ExitTree()
    {
        if (_client != null) _client.RoomChanged -= RefreshPlayers;
    }

    private static Control Page(string name, Control content)
    {
        var scroll = new ScrollContainer { Name = name, HorizontalScrollMode = ScrollContainer.ScrollMode.Disabled };
        content.SizeFlagsHorizontal = SizeFlags.ExpandFill;
        scroll.AddChild(content);
        return scroll;
    }

    // ---------- Som ----------

    private Control BuildSound()
    {
        var row = new HBoxContainer();
        row.AddThemeConstantOverride("separation", 24);
        var col = new VBoxContainer { SizeFlagsHorizontal = SizeFlags.ExpandFill };
        col.AddThemeConstantOverride("separation", 8);
        row.AddChild(col);

        var dev = new OptionButton();
        dev.AddItem("Predefinido do Windows");
        foreach (var d in GodotMicSource.Devices().Where(d => d != "Default")) dev.AddItem(d);
        for (int i = 0; i < dev.ItemCount; i++) if (dev.GetItemText(i) == _audio.InputDevice) dev.Select(i);
        dev.ItemSelected += i => { _audio.InputDevice = i == 0 ? "" : dev.GetItemText((int)i); _voice.ForgetBadMic(_audio.InputDevice); ApplyAudio(); }; // ApplyAudio já reinicia o microfone quando a escolha muda
        col.AddChild(Field("Microfone", dev));

        var mode = new OptionButton();
        mode.AddItem("Sempre ligado");
        mode.AddItem("Pressionar para falar");
        mode.Select((int)_audio.Mode);
        mode.ItemSelected += i => { _audio.Mode = (MicMode)(int)i; ApplyAudio(); };
        col.AddChild(Field("Modo do microfone", mode));

        _keyButton = new Button { Text = InputSetup.KeyName((Key)_audio.TalkKey) };
        _keyButton.Pressed += () => { _waitingKey = true; _keyButton.Text = "Prime uma tecla…"; };
        col.AddChild(Field("Tecla de falar", _keyButton));

        col.AddChild(Slider("Sensibilidade do microfone (ganho)", 0.1, 8, 0.1, _audio.MicGain, v => _audio.MicGain = v, v => $"×{v:0.0}", ApplyAudio));
        col.AddChild(Slider("Corte de ruído", 0, 0.1, 0.002, _audio.NoiseGate, v => _audio.NoiseGate = v, v => v <= 0 ? "desligado" : $"{v:0.000}", ApplyAudio));
        col.AddChild(Slider("Volume das vozes", 0, 1.5, 0.05, _audio.VoiceVolume, v => _audio.VoiceVolume = v, v => $"{v * 100:0}%", ApplyAudio));
        col.AddChild(Slider("Volume dos animais e efeitos", 0, 1.5, 0.05, _audio.EffectsVolume, v => _audio.EffectsVolume = v, v => $"{v * 100:0}%", ApplyAudio));
        col.AddChild(Slider("Volume do som ambiente (pássaros e vento)", 0, 1.5, 0.05, _audio.AmbientVolume, v => _audio.AmbientVolume = v, v => v <= 0 ? "desligado" : $"{v * 100:0}%", ApplyAudio));

        _loop = new CheckBox { Text = "Teste: ouvir o meu microfone" };
        _loop.Toggled += on => { if (on) _voice.Loopback = true; else _voice.StopLoopback(); };
        col.AddChild(_loop);
        _micInfo = UiTheme.Hint("", 520);
        col.AddChild(_micInfo);

        var meterCol = new VBoxContainer();
        meterCol.AddChild(new Label { Text = "Teste", HorizontalAlignment = HorizontalAlignment.Center });
        _meter = new MicMeter { CustomMinimumSize = new Vector2(44, 300) };
        meterCol.AddChild(_meter);
        row.AddChild(meterCol);
        return row;
    }

    private void ApplyAudio() => _voice.ApplyPrefs(_audio);

    // ---------- Volume de cada jogador ----------

    private Control BuildPlayers()
    {
        var col = new VBoxContainer();
        col.AddThemeConstantOverride("separation", 8);
        col.AddChild(UiTheme.Hint("Ajusta ou silencia a voz de cada jogador só para ti. Fica guardado pelo nome do jogador."));
        _players = new VBoxContainer();
        _players.AddThemeConstantOverride("separation", 6);
        col.AddChild(_players);
        return col;
    }

    private void RefreshPlayers()
    {
        if (_players == null) return;
        var room = _client?.Room;
        var others = room?.Members.Where(m => m.Id != _client.PlayerId).ToList();
        string key = others == null ? "" : string.Join("|", others.Select(m => m.Id + m.Name + m.SpeciesId));
        if (key == _playersKey && _players.GetChildCount() > 0) return;
        _playersKey = key;
        foreach (Node n in _players.GetChildren()) { _players.RemoveChild(n); n.QueueFree(); }
        if (others == null || others.Count == 0)
        {
            _players.AddChild(new Label { Text = room == null ? "Entra numa sala para ajustar o volume de cada jogador." : "Ainda não há outros jogadores na sala." });
            return;
        }
        foreach (var m in others)
        {
            string name = m.Name;
            var h = new HBoxContainer();
            h.AddThemeConstantOverride("separation", 10);
            h.AddChild(SpeciesIcons.Rect(SpeciesIcons.ForSpecies(m.SpeciesId), 36));
            h.AddChild(new Label { Text = name, CustomMinimumSize = new Vector2(200, 0) });
            var s = new HSlider { MinValue = 0, MaxValue = 2, Step = 0.05, Value = _audio.VolumeFor(name), SizeFlagsHorizontal = SizeFlags.ExpandFill, SizeFlagsVertical = SizeFlags.ShrinkCenter };
            var v = new Label { CustomMinimumSize = new Vector2(110, 0) };
            var mute = new CheckBox { Text = "Silenciar", ButtonPressed = _audio.VolumeFor(name) <= 0 };
            void Show() => v.Text = s.Value <= 0 ? "silenciado" : $"{s.Value * 100:0}%";
            Show();
            s.ValueChanged += x => { _audio.SetVolumeFor(name, (float)x); mute.SetPressedNoSignal(x <= 0); Show(); };
            mute.Toggled += on => s.Value = on ? 0 : 1;
            h.AddChild(s);
            h.AddChild(v);
            h.AddChild(mute);
            _players.AddChild(h);
        }
    }

    // ---------- Gráficos ----------

    private Control BuildGraphics()
    {
        var col = new VBoxContainer();
        col.AddThemeConstantOverride("separation", 8);
        col.AddChild(Check("Ecrã inteiro", _gfx.Fullscreen, v => _gfx.Fullscreen = v));
        col.AddChild(Check("Sincronização vertical (evita cortes na imagem)", _gfx.VSync, v => _gfx.VSync = v));
        var fps = new OptionButton();
        foreach (var f in GraphicsPrefs.FpsOptions) fps.AddItem(f == 0 ? "Sem limite" : $"{f} por segundo");
        fps.Select(Array.IndexOf(GraphicsPrefs.FpsOptions, _gfx.MaxFps));
        fps.ItemSelected += i => { _gfx.MaxFps = GraphicsPrefs.FpsOptions[i]; ApplyGfx(); };
        col.AddChild(Field("Limite de imagens", fps));
        var q = new OptionButton();
        q.AddItem("Baixa (sem sombras)");
        q.AddItem("Média");
        q.AddItem("Alta (sombras detalhadas, MSAA 4x)");
        q.Select((int)_gfx.Quality);
        q.ItemSelected += i => { _gfx.Quality = (GraphicsQuality)(int)i; ApplyGfx(); };
        col.AddChild(Field("Qualidade", q));
        var aa = new OptionButton();
        aa.AddItem("Desligado");
        aa.AddItem("FXAA (leve, um pouco desfocado)");
        aa.AddItem("SMAA (nítido; recomendado)");
        aa.AddItem("TAA (mais suave, mas desfoca e deixa rasto)");
        aa.Select((int)_gfx.AntiAliasing);
        aa.ItemSelected += i => { _gfx.AntiAliasing = (AntiAliasMode)(int)i; ApplyGfx(); };
        col.AddChild(Field("Antisserrilhado", aa));
        col.AddChild(Slider("Resolução 3D", 0.5, 1, 0.05, _gfx.RenderScale, v => _gfx.RenderScale = v, v => $"{v * 100:0}%", ApplyGfx));
        col.AddChild(Slider("Relva baixa e pedras", 0.25, 1, 0.05, _gfx.DecorDensity, v => _gfx.DecorDensity = v, v => $"{v * 100:0}%", ApplyGfx));
        col.AddChild(UiTheme.Hint("A relva baixa muda a partir da próxima ronda/mapa. A relva alta, arbustos e fetos " +
                                  "(esconderijos dos animais) aparecem sempre a todos, para ninguém ganhar vantagem."));
        col.AddChild(Check("Mostrar imagens por segundo (FPS)", _gfx.ShowFps, v => _gfx.ShowFps = v));
        return col;
    }

    private void ApplyGfx() => _gfx.Apply(GetTree().Root);

    // ---------- Controlos ----------

    private Control BuildControls()
    {
        var col = new VBoxContainer();
        col.AddThemeConstantOverride("separation", 8);
        col.AddChild(Slider("Sensibilidade do rato", 0.2, 3, 0.05, _gfx.MouseSensitivity, v => _gfx.MouseSensitivity = v, v => $"×{v:0.00}", ApplyGfx));
        col.AddChild(Check("Inverter o eixo vertical do rato", _gfx.InvertY, v => _gfx.InvertY = v));
        col.AddChild(Slider("Campo de visão", 60, 100, 1, _gfx.Fov, v => _gfx.Fov = v, v => $"{v:0}°", ApplyGfx));
        col.AddChild(UiTheme.Title("Teclas", 18));
        col.AddChild(new Label { Text = ControlsHelp.Text(null) });
        return col;
    }

    // ---------- Comum ----------

    private void Close()
    {
        _voice.StopLoopback();
        ApplyAudio();
        ApplyGfx();
        Closed?.Invoke();
        QueueFree();
    }

    public override void _Input(InputEvent e)
    {
        if (_waitingKey && e is InputEventKey k && k.Pressed)
        {
            GetViewport().SetInputAsHandled();
            _waitingKey = false;
            if (k.PhysicalKeycode != Key.Escape)
            {
                if (InputSetup.SafeTalkKey(k.PhysicalKeycode) != k.PhysicalKeycode)
                    _keyButton.TooltipText = $"{InputSetup.KeyName(k.PhysicalKeycode)} já é usada no jogo; escolhe outra.";
                else { _audio.TalkKey = (long)k.PhysicalKeycode; _keyButton.TooltipText = ""; }
            }
            _keyButton.Text = InputSetup.KeyName((Key)_audio.TalkKey);
            ApplyAudio();
            return;
        }
        if (e is InputEventKey esc && esc.Pressed && esc.PhysicalKeycode == Key.Escape)
        {
            GetViewport().SetInputAsHandled();
            Close();
        }
    }

    public override void _Process(double delta)
    {
        _meter.Level = _voice.MeterLevel;
        _meter.Live = _voice.MicLive || _loop.ButtonPressed;
        _meter.Threshold = AudioLevelThreshold;
        string src = _voice.Mic == null ? "Microfone desligado." : _voice.MicError ?? $"A usar: {_voice.Mic.Description}.";
        _micInfo.Text = src + " Fala para o microfone: a barra deve subir. A linha branca é o nível mínimo que conta nos desafios de som. " +
                        (_audio.Mode == MicMode.PushToTalk ? $"Mantém {InputSetup.KeyName((Key)_audio.TalkKey)} premida para falar (nos desafios o microfone abre sozinho)." : "");
        RefreshPlayers();
    }

    private static Control Field(string label, Control c)
    {
        var h = new HBoxContainer();
        h.AddChild(new Label { Text = label, CustomMinimumSize = new Vector2(300, 0) });
        c.SizeFlagsHorizontal = SizeFlags.ExpandFill;
        h.AddChild(c);
        return h;
    }

    private Control Check(string label, bool value, Action<bool> set)
    {
        var c = new CheckBox { Text = label, ButtonPressed = value };
        c.Toggled += v => { set(v); ApplyGfx(); };
        return c;
    }

    private static Control Slider(string label, double min, double max, double step, float value, Action<float> set, Func<float, string> fmt, Action apply)
    {
        var s = new HSlider { MinValue = min, MaxValue = max, Step = step, Value = value, SizeFlagsHorizontal = SizeFlags.ExpandFill, SizeFlagsVertical = SizeFlags.ShrinkCenter, CustomMinimumSize = new Vector2(240, 0) };
        var v = new Label { Text = fmt(value), CustomMinimumSize = new Vector2(100, 0) };
        s.ValueChanged += x => { set((float)x); v.Text = fmt((float)x); apply(); };
        var h = new HBoxContainer();
        h.AddChild(new Label { Text = label, CustomMinimumSize = new Vector2(300, 0) });
        h.AddChild(s);
        h.AddChild(v);
        return h;
    }
}

/// <summary>Texto de ajuda das teclas (partilhado pelas definições e pela ajuda na partida).</summary>
public static class ControlsHelp
{
    /// <param name="role">null = todas; "cacador", "animal" ou "espectador".</param>
    public static string Text(string role)
    {
        string talk = InputSetup.KeyName(InputSetup.CurrentTalkKey);
        string common = $"W A S D — andar     Shift — correr     Rato — olhar\n{talk} — falar (Pressionar para falar)     Esc — menu / libertar o rato";
        return role switch
        {
            "cacador" => common + "\nClique esquerdo — disparar (atingir um NPC custa tempo!)     G — pôr o cão de guarda\nMunições limitadas: recarrega no círculo amarelo dentro da cabana.",
            "animal" => common + "\nRoda do rato — aproximar/afastar a câmara     C — deixar um coco (diversão; cuidado, denuncia-te!)\nE — fazer a missão (no sítio certo; E outra vez cancela)     Tab (manter) — ver as tuas missões\nF — rasteira (por trás do Caçador, a 2 m)\nFaz barulho perto do Caçador e cumpre missões e desafios de som para ganhar pontos.",
            "espectador" => "Q / E — mudar o jogador que estás a ver     Rato — rodar a câmara     Esc — menu",
            _ => common + "\nCaçador: clique esquerdo — disparar · G — cão de guarda (recarga na cabana)\nAnimal: roda do rato — aproximar/afastar a câmara · C — deixar um coco · E — fazer missão · Tab — ver missões · F — rasteira\nEspectador: Q / E — mudar de jogador",
        };
    }
}
