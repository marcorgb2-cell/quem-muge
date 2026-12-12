using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Threading.Tasks;
using Godot;
using QuemMuge.Client.Audio;
using QuemMuge.Client.Game;
using QuemMuge.Client.Net;
using QuemMuge.Client.UI;
using QuemMuge.Server;
using QuemMuge.Shared;
using QuemMuge.Shared.Net;

namespace QuemMuge.Client;

/// <summary>
/// Controla os ecrãs do jogo (menu → lobby → partida) e as ligações: o cliente de rede e,
/// para quem aloja, o servidor que corre dentro do próprio jogo.
///
/// Automação (testes com várias janelas): --qm-nome=, --qm-perfil=&lt;ficheiro&gt;,
/// --qm-alojar[=personalizada], --qm-sala=&lt;nome&gt;, --qm-entrar=&lt;código&gt;[@ip[:porta]],
/// --qm-entrar-lista, --qm-especie=&lt;id&gt;, --qm-iniciar=&lt;n.º jogadores&gt;,
/// --qm-mover=x,y [--qm-correr], --qm-captura-em=lobby|jogo, --qm-frames=N,
/// --qm-screenshot=&lt;png&gt;, --qm-sair-apos=&lt;segundos&gt;,
/// --qm-rede-lenta=ms,perda%,variação (ligação má simulada), --qm-mic=som|silencio|alternado (microfone simulado), --qm-gravar (grava 2 s ao entrar no lobby),
/// --qm-ptt (Pressionar para falar), --qm-desafio-em=&lt;s&gt; (anfitrião: força um desafio de som),
/// --qm-calar-no-jogo (microfone simulado fica em silêncio na partida), --qm-captura-apos=&lt;s&gt;, --qm-mudo,
/// --qm-abrir-som (abre as definições de som no lobby), --qm-cacar[=npc] (Caçador automático),
/// --qm-captura-em=menu|resultados|final (menu, fim de ronda, lobby depois da partida),
/// --qm-abrir-som[=som|jogadores|graficos|controlos] (abre as definições nesse separador),
/// --qm-coco=&lt;s&gt; (Animal deixa um coco de N em N segundos), --qm-papel=... (abre o modo de teste),
/// --qm-trocar-microfone (com --qm-abrir-som: troca de microfone de 2 em 2 s e mede travagens).
/// </summary>
public partial class App : Node
{
    public GameClient Client { get; private set; }
    public VoiceChat Voice { get; private set; }
    public GameServer HostedServer { get; private set; }
    public Profile Profile { get; private set; }
    public Node CurrentScreen { get; private set; }

    private LanBrowser _browser;
    private MainMenu _menu;
    private Action _onConnected;
    private double _nextRefresh;
    private Dictionary<string, string> _args;
    private double _joinSearchUntil;
    private string _joinSearchCode;

    public override void _Ready()
    {
        MicGuard.Install();
        _args = OS.GetCmdlineUserArgs().Where(a => a.StartsWith("--qm-"))
            .Select(a => a[5..].Split('=', 2)).ToDictionary(p => p[0], p => p.Length > 1 ? p[1] : "");
        if (_args.TryGetValue("perfil", out var prof)) Profile.OverridePath = prof;
        Profile = Profile.Load();
        if (_args.TryGetValue("nome", out var nm)) Profile.Name = nm;

        InputSetup.Ensure();
        UiTheme.Apply();
        _screens = new Control { Name = "Ecras", MouseFilter = Control.MouseFilterEnum.Ignore };
        AddChild(_screens);
        GetViewport().SizeChanged += FitScreens;
        var icons = new Node { Name = "Retratos" };
        AddChild(icons);
        SpeciesIcons.Init(icons);
        if (_args.ContainsKey("monitor") || _args.ContainsKey("screenshot")) Profile.Graphics.Fullscreen = false; // testes: sempre em janela
        // --qm-qualidade=baixa|media|alta: medir o desempenho (sem limite de imagens nem sincronização).
        if (_args.TryGetValue("qualidade", out var q))
        {
            Profile.Graphics.Quality = q switch { "baixa" => GraphicsQuality.Baixa, "media" => GraphicsQuality.Media, _ => GraphicsQuality.Alta };
            Profile.Graphics.VSync = false;
            Profile.Graphics.MaxFps = 0;
        }
        Profile.Graphics.Apply(GetTree().Root);
        BuildFpsCounter();
        Client = new GameClient { Name = "Cliente" };
        AddChild(Client);
        Client.Connected += () => { var a = _onConnected; _onConnected = null; a?.Invoke(); };
        Client.ConnectionFailed += msg => ShowMenu(msg);
        Client.RoomChanged += OnRoomChanged;
        Client.RoomLeft += why => ShowMenu(string.IsNullOrEmpty(why) ? "" : why);
        Client.ErrorReceived += msg => { if (_menu != null) _menu.Status.Text = msg; };
        if (_args.TryGetValue("mic", out var mic)) VoiceChat.ForcedSimulation = mic == "" ? "som" : mic;
        // --qm-rede-lenta=atraso_ms[,perda_%[,variação_ms]]: imita uma ligação má (só neste jogo).
        if (_args.TryGetValue("rede-lenta", out var lag))
        {
            var p = lag.Split(',');
            int ms = p.Length > 0 && int.TryParse(p[0], out var a) ? a : 150;
            float loss = p.Length > 1 && float.TryParse(p[1], System.Globalization.CultureInfo.InvariantCulture, out var b) ? b / 100f : 0.03f;
            int jit = p.Length > 2 && int.TryParse(p[2], out var c) ? c : ms / 5;
            QuemMuge.Client.Net.GameClient.SimulatedNetwork = (ms, loss, jit);
            GD.Print($"[rede] ligação simulada: {ms} ms, {loss * 100:0.#}% perda, ±{jit} ms");
        }
        if (_args.ContainsKey("ptt")) Profile.Audio.Mode = MicMode.PushToTalk;
        Voice = new VoiceChat { Name = "Voz", Client = Client };
        AddChild(Voice);
        Voice.ApplyPrefs(Profile.Audio);
        AddChild(new AmbientSound { Name = "SomAmbiente" });
        if (_args.ContainsKey("mudo")) AudioServer.SetBusMute(0, true);
        if (_args.Count > 0) Client.ErrorReceived += msg => GD.Print("[erro do servidor] " + msg);
        Client.RoundEnded += r =>
        {
            if (_args.Count > 0) GD.Print($"[ronda {r.Round}/{r.Rounds}] {r.Winner}: {r.Reason}");
            AutomationOnState("resultados");
        };
        Client.ShotFired += s => { if (_args.Count > 0) GD.Print($"[tiro] {s.Kind} alvo={s.TargetId}"); };
        Client.PoopDropped += p => { if (_args.Count > 0) GD.Print($"[coco] #{p.Id} de {p.OwnerId} em ({p.Position.X:0.0}, {p.Position.Z:0.0})"); };
        Voice.RecordingFinished += err => { if (_args.Count > 0 && err != null) GD.Print("[gravação] " + err); };
        _browser = new LanBrowser();
        ShowMenu("");
        RunAutomation();
        AutomationOnState("menu");
        if (_args.ContainsKey("testar-microfone")) _ = ProbeMicrophone();
    }

    public override void _ExitTree()
    {
        _browser?.Dispose();
        Profile?.Save();
    }

    private bool _settingsOpen;
    private Control _screens;

    private void FitScreens()
    {
        if (_screens == null) return;
        _screens.Position = Vector2.Zero;
        _screens.Size = GetViewport().GetVisibleRect().Size;
    }

    public override void _Process(double delta)
    {
        if (_fps != null)
        {
            _fps.Visible = GraphicsPrefs.Current.ShowFps;
            if (_fps.Visible) _fps.Text = $"{Engine.GetFramesPerSecond():0} FPS";
        }
        _browser.Poll();
        double now = Time.GetTicksMsec() / 1000.0;
        if (_menu != null)
        {
            if (now >= _nextRefresh) { _nextRefresh = now + 3; _browser.Query(); }
            _menu.SetRooms(_browser.Found);
            UpdateServerInfo();
        }
        if (_joinSearchCode != null)
        {
            var found = _browser.FindCode(_joinSearchCode);
            if (found != null) { string code = _joinSearchCode; _joinSearchCode = null; ConnectAndJoin(found.Address, found.Port, code); }
            else if (now > _joinSearchUntil)
            {
                _menu?.SetStatusSafe($"Não encontrei a sala {_joinSearchCode} na rede. Confirma o código ou usa \"Ligar por IP\".");
                _joinSearchCode = null;
            }
        }
    }

    // ---------- Ecrãs ----------

    private void SetScreen(Node screen)
    {
        if (CurrentScreen != null) { CurrentScreen.GetParent()?.RemoveChild(CurrentScreen); CurrentScreen.QueueFree(); }
        CurrentScreen = screen;
        _menu = screen as MainMenu;
        // Ecrãs de interface ficam dentro de um contentor com o tamanho da janela (assim as
        // âncoras "ecrã inteiro" funcionam sempre, mesmo no primeiro ecrã criado no arranque).
        if (screen is Control) { FitScreens(); _screens.AddChild(screen); }
        else AddChild(screen);
    }

    public void ShowMenu(string message)
    {
        if (_menu == null)
        {
            var menu = new MainMenu { Name = "Menu" };
            SetScreen(menu);
            menu.NameEdit.Text = Profile.Name;
            menu.RoomNameEdit.Text = string.IsNullOrEmpty(Profile.LastRoomName) ? $"Sala de {Profile.Name}" : Profile.LastRoomName;
            menu.AddressEdit.Text = Profile.LastAddress;
            menu.HostRequested += Host;
            menu.JoinRequested += JoinFromFields;
            menu.JoinFoundRequested += f => { SaveMenuFields(); ConnectAndJoin(f.Address, f.Port, f.Room.Code); };
            menu.RefreshRequested += () => _browser.Query();
            menu.SandboxRequested += () => SetScreen(new SandboxGame { Name = "Teste" });
            menu.StopServerRequested += StopHostedServer;
            menu.SettingsRequested += tab => OpenSettings(menu, tab);
            _browser.Query();
        }
        Input.MouseMode = Input.MouseModeEnum.Visible;
        _menu.Status.Text = message ?? "";
        Voice.ReleaseMic(); // fora das salas o microfone fica desligado
    }

    private void OnRoomChanged()
    {
        var room = Client.Room;
        if (room == null) return;
        if (room.Phase == RoomPhase.Playing)
        {
            if (CurrentScreen is NetworkGame g && g.Client.Room?.MatchId == _shownMatch) return;
            _shownMatch = room.MatchId;
            var game = new NetworkGame(Client, Voice);
            game.LeaveRequested += LeaveRoom;
            game.SettingsRequested += tab => OpenSettings(game, tab);
            SetScreen(game);
            AutomationOnState("jogo");
        }
        else if (CurrentScreen is not LobbyScreen)
        {
            var lobby = new LobbyScreen(Client, Voice) { Name = "Lobby", HostAddresses = HostAddressText() };
            lobby.LeaveRequested += LeaveRoom;
            lobby.SettingsRequested += tab => OpenSettings(lobby, tab);
            Voice.AnchorFor = null;
            Voice.EnsureMic();
            SetScreen(lobby);
            AutomationOnState(Client.LastResult?.Final == true ? "final" : "lobby");
        }
    }

    private int _shownMatch = -1;

    private void LeaveRoom()
    {
        Client.LeaveRoom();
        Client.Disconnect();
        ShowMenu("Saíste da sala.");
    }

    private Label _fps;

    private void BuildFpsCounter()
    {
        var layer = new CanvasLayer { Layer = 50 };
        _fps = new Label { Position = new Vector2(8, 4), MouseFilter = Control.MouseFilterEnum.Ignore };
        _fps.AddThemeColorOverride("font_outline_color", Colors.Black);
        _fps.AddThemeConstantOverride("outline_size", 6);
        _fps.SetAnchorsPreset(Control.LayoutPreset.BottomLeft);
        _fps.Position = new Vector2(8, -30);
        layer.AddChild(_fps);
        AddChild(layer);
    }

    /// <summary>Abre as definições pessoais por cima do ecrã atual; guarda no perfil ao fechar.</summary>
    public void OpenSettings(Node over, SettingsTab tab = SettingsTab.Som)
    {
        if (_settingsOpen) return;
        _settingsOpen = true;
        var layer = new CanvasLayer { Layer = 20 };
        var dim = new ColorRect { Color = new Color(0, 0, 0, 0.5f) };
        dim.SetAnchorsAndOffsetsPreset(Control.LayoutPreset.FullRect);
        layer.AddChild(dim);
        var center = new CenterContainer();
        center.SetAnchorsAndOffsetsPreset(Control.LayoutPreset.FullRect);
        layer.AddChild(center);
        var panel = new SettingsPanel(Voice, Profile, Client, tab);
        var room = Client.Room;
        if (room != null) panel.AudioLevelThreshold = QuemMuge.Shared.Audio.AudioLevel.ToMeter(MatchSettings.FromJson(room.SettingsJson).MinSoundIntensity);
        center.AddChild(panel);
        bool wasCaptured = Input.MouseMode == Input.MouseModeEnum.Captured;
        Input.MouseMode = Input.MouseModeEnum.Visible;
        bool micWasOn = Voice.Mic != null;
        panel.Closed += () =>
        {
            _settingsOpen = false;
            Profile.Save();
            layer.QueueFree();
            if (!micWasOn && Client.Room == null) Voice.ReleaseMic();
            if (wasCaptured && IsInstanceValid(over) && over is NetworkGame) Input.MouseMode = Input.MouseModeEnum.Captured;
        };
        over.AddChild(layer);
        if (_args.ContainsKey("trocar-microfone")) _ = CycleMicrophones(panel);
        if (_args.ContainsKey("simular-micro-mau")) _ = SimulateBadMicrophone(panel);
    }

    /// <summary>Diagnóstico (<c>--qm-trocar-microfone</c>): troca de microfone nas definições de 2 em 2 s e mede travagens.</summary>
    private async Task CycleMicrophones(SettingsPanel panel)
    {
        var dev = FindChild<OptionButton>(panel);
        GD.Print($"[trocar] {dev?.ItemCount ?? 0} opções");
        for (int k = 0; dev != null && k < 8 && IsInstanceValid(dev); k++)
        {
            await ToSignal(GetTree().CreateTimer(2), SceneTreeTimer.SignalName.Timeout);
            int i = (k + 1) % dev.ItemCount;
            ulong t0 = Time.GetTicksMsec();
            dev.Select(i);
            dev.EmitSignal(OptionButton.SignalName.ItemSelected, i);
            GD.Print($"[trocar] {dev.GetItemText(i)}: {Time.GetTicksMsec() - t0} ms; em uso {AudioServer.InputDevice}; erro {Voice.MicError}");
            ulong worst = 0, last = Time.GetTicksMsec();
            for (int f = 0; f < 60; f++) { await ToSignal(GetTree(), SceneTree.SignalName.ProcessFrame); ulong n = Time.GetTicksMsec(); worst = Math.Max(worst, n - last); last = n; }
            GD.Print($"[trocar] pior frame a seguir: {worst} ms; nível {Voice.MeterLevel:0.000}");
        }
        GD.Print("[trocar] fim");
    }

    /// <summary>Teste (<c>--qm-simular-micro-mau</c>): imita o erro do motor de um microfone com mais de 2 canais.</summary>
    private async Task SimulateBadMicrophone(SettingsPanel panel)
    {
        await ToSignal(GetTree().CreateTimer(2), SceneTreeTimer.SignalName.Timeout);
        GD.Print($"[simular] antes: {Voice.Mic?.GetType().Name}; erro {Voice.MicError}");
        for (int i = 0; i < 50; i++) GD.PushError("WASAPI: " + MicGuard.ChannelError + "!");
        await ToSignal(GetTree().CreateTimer(1), SceneTreeTimer.SignalName.Timeout);
        GD.Print($"[simular] depois: {Voice.Mic?.GetType().Name}; erro {Voice.MicError}");
        GetViewport().GetTexture().GetImage().SavePng(_args.GetValueOrDefault("screenshot", "user://micro.png"));
        var dev = FindChild<OptionButton>(panel);
        int other = dev.Selected == 2 ? 1 : 2;
        dev.Select(other);
        dev.EmitSignal(OptionButton.SignalName.ItemSelected, other);
        await ToSignal(GetTree().CreateTimer(1), SceneTreeTimer.SignalName.Timeout);
        GD.Print($"[simular] outro microfone: {Voice.Mic?.GetType().Name} {Voice.Mic?.Description}; erro {Voice.MicError ?? "nenhum"}");
        GD.Print("[simular] fim");
    }

    private static T FindChild<T>(Node n) where T : Node
    {
        foreach (Node c in n.GetChildren()) { if (c is T t) return t; var r = FindChild<T>(c); if (r != null) return r; }
        return null;
    }

    // ---------- Alojar / entrar ----------

    private void SaveMenuFields()
    {
        if (_menu == null) return;
        Profile.Name = Names.CleanPlayerName(_menu.NameEdit.Text);
        Profile.LastRoomName = _menu.RoomNameEdit.Text.Trim();
        Profile.LastAddress = _menu.AddressEdit.Text.Trim();
        Profile.Save();
    }

    public void Host(bool custom)
    {
        SaveMenuFields();
        if (HostedServer == null)
        {
            var server = new GameServer { Name = "Servidor", ServerName = $"PC de {Profile.Name}" };
            AddChild(server);
            string err = server.Start();
            if (err != null) { server.QueueFree(); ShowMenu(err); return; }
            HostedServer = server;
        }
        var settings = MatchSettings.Defaults();
        settings.RoomName = string.IsNullOrWhiteSpace(Profile.LastRoomName) ? $"Sala de {Profile.Name}" : Profile.LastRoomName;
        settings.IsPublic = _menu?.PublicCheck.ButtonPressed ?? true;
        if (_args.TryGetValue("sala", out var sala)) settings.RoomName = sala;
        // Automação: --qm-tempo=<s> (tempo inicial da ronda) e --qm-rondas=<n>.
        if (_args.TryGetValue("tempo", out var tempo) && int.TryParse(tempo, out var ts)) settings.InitialTimeSec = ts;
        if (_args.TryGetValue("rondas", out var rondas) && int.TryParse(rondas, out var rs)) settings.Rounds = rs;
        // Automação: --qm-hora-do-dia=manha|meiodia|fimdetarde|noite|ciclo[:minutos].
        if (_args.TryGetValue("hora-do-dia", out var hd))
        {
            var parts = hd.Split(':');
            settings.TimeOfDay = parts[0] switch
            {
                "manha" => TimeOfDay.Manha, "meiodia" => TimeOfDay.MeioDia, "fimdetarde" => TimeOfDay.FimDeTarde,
                "noite" => TimeOfDay.Noite, _ => TimeOfDay.Ciclo,
            };
            if (parts.Length > 1 && int.TryParse(parts[1], out var mins)) settings.DayCycleMinutes = mins;
            settings.Sanitize();
        }
        _onConnected = () => Client.CreateRoom(settings, custom);
        _menu?.SetStatusSafe("A criar a sala…");
        Client.Connect("127.0.0.1", HostedServer.Port, Profile.Name);
    }

    private void JoinFromFields()
    {
        SaveMenuFields();
        string code = _menu.CodeEdit.Text.Trim().ToUpperInvariant();
        string addr = _menu.AddressEdit.Text.Trim();
        if (addr != "")
        {
            var (host, port) = ParseAddress(addr);
            if (host == null) { _menu.Status.Text = "Endereço inválido."; return; }
            if (code == "") { _menu.Status.Text = "Escreve também o código da sala."; return; }
            ConnectAndJoin(host, port, code);
            return;
        }
        if (code == "") { _menu.Status.Text = "Escreve o código da sala (ou escolhe uma sala da lista)."; return; }
        // Sem IP: procura o código na rede (LAN / Hamachi / Radmin / ZeroTier).
        _joinSearchCode = code;
        _joinSearchUntil = Time.GetTicksMsec() / 1000.0 + 2.5;
        _browser.Query(code);
        _menu.Status.Text = $"A procurar a sala {code} na rede…";
    }

    public static (string host, int port) ParseAddress(string text)
    {
        text = (text ?? "").Trim();
        if (text == "") return (null, 0);
        int port = NetConfig.GamePort;
        int colon = text.LastIndexOf(':');
        if (colon > 0 && text.IndexOf(':') == colon)
        {
            if (!int.TryParse(text[(colon + 1)..], NumberStyles.None, CultureInfo.InvariantCulture, out port) || port is < 1 or > 65535) return (null, 0);
            text = text[..colon];
        }
        return (text, port);
    }

    public void ConnectAndJoin(string address, int port, string code)
    {
        _onConnected = () => Client.JoinRoom(code);
        _menu?.SetStatusSafe($"A ligar a {address}:{port}…");
        Client.Connect(address, port, Profile.Name);
    }

    private void StopHostedServer()
    {
        if (HostedServer == null) return;
        HostedServer.Stop();
        HostedServer.QueueFree();
        HostedServer = null;
    }

    private string HostAddressText()
    {
        if (HostedServer == null) return "";
        var addrs = LanBrowser.LocalAddresses().Select(a => $"{a.address} ({a.adapter})");
        return $"O servidor está no teu PC (porta UDP {HostedServer.Port}). Para \"Ligar por IP\" os amigos usam um destes endereços: " +
               string.Join(", ", addrs);
    }

    private void UpdateServerInfo()
    {
        if (_menu == null) return;
        if (HostedServer == null) { _menu.SetServerInfo("", false); return; }
        int rooms = HostedServer.Rooms.Rooms.Count();
        _menu.SetServerInfo($"O teu servidor está ligado (porta {HostedServer.Port}, {rooms} sala(s)). Se o fechares, as salas dele terminam.", true);
    }

    // ---------- Automação ----------

    private void RunAutomation()
    {
        if (_args.TryGetValue("alojar", out var mode)) Host(mode == "personalizada");
        else if (_args.TryGetValue("entrar", out var target))
        {
            string code = target, addr = null;
            int at = target.IndexOf('@');
            if (at >= 0) { code = target[..at]; addr = target[(at + 1)..]; }
            if (addr != null) { var (h, p) = ParseAddress(addr); ConnectAndJoin(h, p, code); }
            else { _menu.CodeEdit.Text = code; JoinFromFields(); }
        }
        else if (_args.ContainsKey("entrar-lista")) _ = JoinFirstListed();
        else if (_args.ContainsKey("papel")) SetScreen(new SandboxGame { Name = "Teste" }); // capturas do modo de teste
        if (_args.TryGetValue("sair-apos", out var s)) _ = QuitAfter(float.Parse(s, CultureInfo.InvariantCulture));
    }

    private async Task JoinFirstListed()
    {
        for (int i = 0; i < 600; i++)
        {
            await ToSignal(GetTree(), SceneTree.SignalName.ProcessFrame);
            var f = _browser.Found.FirstOrDefault(r => r.Room.Public);
            if (f != null) { ConnectAndJoin(f.Address, f.Port, f.Room.Code); return; }
            if (i % 60 == 0) _browser.Query();
        }
    }

    /// <summary>Animal automático (testes): deixa um coco de <paramref name="every"/> em <paramref name="every"/> segundos.</summary>
    private async Task PoopLoop(float every)
    {
        double next = 0;
        while (IsInsideTree())
        {
            await ToSignal(GetTree(), SceneTree.SignalName.ProcessFrame);
            if (CurrentScreen is not NetworkGame game) continue;
            game.AutomationControlled = true;
            double now = Time.GetTicksMsec() / 1000.0;
            if (now >= next && game.TryPoop()) { next = now + every; GD.Print("[coco] pedido"); }
        }
    }

    /// <summary>Caçador automático (só para testes): vai até ao alvo mais próximo e dispara.</summary>
    private readonly HashSet<string> _loops = new();

    private async Task HuntLoop(string mode)
    {
        bool npcFirst = mode == "npc";
        while (IsInsideTree())
        {
            await ToSignal(GetTree(), SceneTree.SignalName.PhysicsFrame);
            if (CurrentScreen is not NetworkGame game || game.Player is not LocalPlayer lp) continue;
            game.AutomationControlled = true;
            if (Client.Me?.PlayingAs != Team.Hunter) continue; // nas rondas como Animal mandam os outros pilotos
            var cands = npcFirst ? game.Npcs.Values : game.Remotes.Values.Where(a => a.Role == Role.Animal);
            var target = cands.OrderBy(a => a.GlobalPosition.DistanceTo(lp.GlobalPosition)).FirstOrDefault();
            if (target == null) { lp.ScriptedMove = Vector2.Zero; continue; }
            var eye = lp.GlobalPosition + Vector3.Up * MoverParams.HunterEyeHeight;
            var d = target.GlobalPosition + Vector3.Up * target.Height * 0.5f - eye;
            var flat = new Vector2(d.X, d.Z);
            lp.Rig.Yaw = Movement.YawOf(flat.Normalized());
            lp.Rig.Pitch = Mathf.Atan2(d.Y, flat.Length());
            if (flat.Length() > 9f) { lp.ScriptedMove = new Vector2(0, 1); lp.ScriptedRun = true; }
            else
            {
                lp.ScriptedMove = Vector2.Zero;
                if (mode != "olhar" && game.TryShoot() && npcFirst) npcFirst = false;
            }
        }
    }

    /// <summary>
    /// Animal automático (testes, <c>--qm-missoes</c>): vai ao sítio da missão pendente mais perto,
    /// carrega em E e espera que acabe; se ficar preso, contorna e acaba por passar à seguinte.
    /// </summary>
    private async Task MissionLoop()
    {
        var rng = new Random(Client.PlayerId);
        int current = -1;
        double started = 0, stuckCheck = 0, detourUntil = 0;
        float detourYaw = 0;
        Vector2 lastPos = Vector2.Zero;
        var skipped = new HashSet<int>();
        while (IsInsideTree())
        {
            await ToSignal(GetTree(), SceneTree.SignalName.PhysicsFrame);
            if (CurrentScreen is not NetworkGame game || game.Player is not LocalPlayer lp || Client.Me?.PlayingAs != Team.Animal) continue;
            game.AutomationControlled = true;
            double now = Time.GetTicksMsec() / 1000.0;
            if (lp.Frozen) { lp.ScriptedMove = Vector2.Zero; continue; } // a meio da ação (ou à espera da resposta)
            if (game.MissionHere() >= 0) { lp.ScriptedMove = Vector2.Zero; game.Interact(); await ToSignal(GetTree().CreateTimer(1.2), SceneTreeTimer.SignalName.Timeout); continue; }
            var pos = lp.Mover.State.Position;
            var pending = Client.Missions.Where(m => !m.done && !skipped.Contains(m.id)).Select(m => MissionCatalog.Get(m.id)).ToList();
            if (pending.Count == 0) { lp.ScriptedMove = Vector2.Zero; if (skipped.Count > 0) skipped.Clear(); continue; }
            var target = pending.Select(m => (m, p: MissionCatalog.Nearest(m, game.Map, pos))).Where(x => x.p != null)
                                .OrderBy(x => x.p.Value.DistanceTo(pos)).FirstOrDefault();
            if (target.m == null) continue;
            if (target.m.Id != current) { current = target.m.Id; started = now; GD.Print($"[missao-auto] a caminho de: {target.m.Name} ({target.p.Value.DistanceTo(pos):0} m)"); }
            if (now - started > 45) { skipped.Add(current); current = -1; continue; }
            if (now >= stuckCheck)
            {
                if (pos.DistanceTo(lastPos) < 0.8f && now > detourUntil) { detourUntil = now + 1.4; detourYaw = (rng.Next(2) * 2 - 1) * 1.3f; }
                lastPos = pos; stuckCheck = now + 2.0;
            }
            float yaw = Movement.YawOf((target.p.Value - pos).Normalized());
            lp.Rig.Yaw = now < detourUntil ? yaw + detourYaw : yaw;
            lp.ScriptedMove = new Vector2(0, 1);
            lp.ScriptedRun = target.p.Value.DistanceTo(pos) > 6f;
        }
    }

    /// <summary>Animal automático (<c>--qm-rasteira</c>): vai para trás do Caçador e passa-lhe uma rasteira.</summary>
    private async Task TripLoop()
    {
        double nextTry = 0, stuckCheck = 0, detourUntil = 0;
        float detour = 0;
        Vector2 lastPos = Vector2.Zero;
        var rng = new Random(Client.PlayerId);
        while (IsInsideTree())
        {
            await ToSignal(GetTree(), SceneTree.SignalName.PhysicsFrame);
            if (CurrentScreen is not NetworkGame game || game.Player is not LocalPlayer lp || Client.Me?.PlayingAs != Team.Animal) continue;
            game.AutomationControlled = true;
            var hunter = game.Remotes.Values.FirstOrDefault(r => r.Role == Role.Hunter);
            if (hunter == null) continue;
            double now = Time.GetTicksMsec() / 1000.0;
            var h = hunter.Latest;
            var behind = h.Position - Movement.Forward(h.Yaw) * 1.3f;
            var pos = lp.Mover.State.Position;
            float dist = behind.DistanceTo(pos);
            if (dist < 0.6f)
            {
                lp.ScriptedMove = Vector2.Zero;
                if (now >= nextTry) { nextTry = now + 0.7; game.TryTrip(); }
                continue;
            }
            if (now >= stuckCheck)
            {
                if (pos.DistanceTo(lastPos) < 0.8f && now > detourUntil) { detourUntil = now + 1.4; detour = (rng.Next(2) * 2 - 1) * 1.3f; }
                lastPos = pos; stuckCheck = now + 2.0;
            }
            float yaw = Movement.YawOf((behind - pos).Normalized());
            lp.Rig.Yaw = now < detourUntil ? yaw + detour : yaw;
            lp.ScriptedMove = new Vector2(0, 1);
            lp.ScriptedRun = dist > 5f;
        }
    }

    /// <summary>Caçador automático (<c>--qm-cao=s</c>): em cada ronda como Caçador, passados s segundos põe o cão.</summary>
    private async Task DogLoop(float seconds)
    {
        NetworkGame done = null;
        while (IsInsideTree())
        {
            await ToSignal(GetTree().CreateTimer(0.5), SceneTreeTimer.SignalName.Timeout);
            if (CurrentScreen is not NetworkGame g || g == done || g.Player == null || Client.Me?.PlayingAs != Team.Hunter) continue;
            done = g;
            await DogAfter(seconds);
        }
    }

    private async Task DogAfter(float seconds)
    {
        await ToSignal(GetTree().CreateTimer(seconds), SceneTreeTimer.SignalName.Timeout);
        if (CurrentScreen is NetworkGame game && game.Player is LocalPlayer lp)
        {
            game.AutomationControlled = true;
            lp.Rig.Pitch = -0.35f;
            await ToSignal(GetTree(), SceneTree.SignalName.ProcessFrame);
            GD.Print("[cao] pedido: " + game.PlaceDog());
            await ToSignal(GetTree().CreateTimer(0.5), SceneTreeTimer.SignalName.Timeout);
            lp.Rig.Pitch = -0.05f;
        }
    }

    /// <summary>
    /// Diagnóstico do microfone real (<c>--qm-testar-microfone</c>): lista os microfones, ouve 4 s e
    /// diz se chega som (tudo a zero costuma ser a privacidade do Windows a bloquear o acesso).
    /// </summary>
    private async Task ProbeMicrophone()
    {
        GD.Print("[microfone] dispositivos: " + string.Join(" | ", AudioServer.GetInputDeviceList()));
        GD.Print("[microfone] em uso: " + AudioServer.InputDevice + "; entrada ativa nas definições do projeto: " +
                 ProjectSettings.GetSetting("audio/driver/enable_input"));
        Voice.ReleaseMic();
        Voice.EnsureMic();
        GD.Print("[microfone] " + (Voice.MicError ?? "ligado: " + Voice.Mic.Description));
        float max = 0, sum = 0;
        int n = 0;
        ulong until = Time.GetTicksMsec() + 4000;
        while (Time.GetTicksMsec() < until)
        {
            await ToSignal(GetTree(), SceneTree.SignalName.ProcessFrame);
            max = Math.Max(max, Voice.LastRms);
            sum += Voice.LastRms;
            n++;
        }
        string verdict = max <= 0 ? "SEM SINAL (zeros): microfone bloqueado ou desligado"
            : max < Voice.Prefs.NoiseGate ? "só ruído de fundo (funciona, mas ninguém falou)"
            : "SOM DETETADO";
        GD.Print($"[microfone] nível máximo {max:0.0000}, médio {(n > 0 ? sum / n : 0):0.0000} (corte de ruído {Voice.Prefs.NoiseGate:0.000}) → {verdict}");
        GetTree().Quit();
    }

    /// <summary>Mede as imagens por segundo durante a partida (média, 1 % mais lentas, pior imagem).</summary>
    private async Task MeasureFps(float seconds)
    {
        await ToSignal(GetTree().CreateTimer(3.0), SceneTreeTimer.SignalName.Timeout); // aquecimento
        var frames = new List<double>();
        ulong start = Time.GetTicksUsec(), last = start;
        long draws = 0;
        while ((Time.GetTicksUsec() - start) / 1e6 < seconds)
        {
            await ToSignal(GetTree(), SceneTree.SignalName.ProcessFrame);
            ulong now = Time.GetTicksUsec();
            frames.Add((now - last) / 1000.0);
            last = now;
            draws += (long)RenderingServer.GetRenderingInfo(RenderingServer.RenderingInfo.TotalDrawCallsInFrame);
        }
        if (frames.Count < 2) return;
        var sorted = frames.OrderByDescending(f => f).ToList();
        double avgMs = frames.Average();
        double low1 = sorted.Take(Math.Max(1, frames.Count / 100)).Average();
        var size = GetViewport().GetVisibleRect().Size;
        GD.Print($"[desempenho] {Profile.Graphics.Quality}, {size.X}x{size.Y}, escala 3D {Profile.Graphics.RenderScale:0.##}: " +
                 $"{1000 / avgMs:0} FPS de média, 1% mais lentas {1000 / low1:0} FPS, pior imagem {sorted[0]:0.0} ms, " +
                 $"{draws / frames.Count} chamadas de desenho, memória {OS.GetStaticMemoryUsage() / 1048576} MB, " +
                 $"vídeo {RenderingServer.GetRenderingInfo(RenderingServer.RenderingInfo.VideoMemUsed) / 1048576} MB, " +
                 $"placa: {RenderingServer.GetVideoAdapterName()}");
    }

    private async Task ForceChallengeAfter(float seconds)
    {
        await ToSignal(GetTree().CreateTimer(seconds), SceneTreeTimer.SignalName.Timeout);
        foreach (var room in HostedServer.Rooms.Rooms) room.Audio.StartChallengeNow(HostedServer.Now);
    }

    private async Task QuitAfter(float seconds)
    {
        await ToSignal(GetTree().CreateTimer(seconds), SceneTreeTimer.SignalName.Timeout);
        GD.Print($"[voz] enviados {Voice.PacketsSent} blocos; recebidos {Voice.PacketsReceived} de {Voice.SpeakersHeard.Count} jogador(es); " +
                 $"gravações: {Voice.Recordings.All.Count}; microfone: {Voice.Mic?.Description ?? "desligado"}");
        GetTree().Quit();
    }

    private static SettingsTab ParseTab(string s) => s switch
    {
        "jogadores" => SettingsTab.Jogadores, "graficos" => SettingsTab.Graficos, "controlos" => SettingsTab.Controlos, _ => SettingsTab.Som,
    };

    private readonly HashSet<string> _automationDone = new();

    private async void AutomationOnState(string state)
    {
        if (!_automationDone.Add(state)) return;
        if (state == "menu" && _args.TryGetValue("abrir-som", out var menuTab) && _args.GetValueOrDefault("captura-em") == "menu")
            OpenSettings(CurrentScreen, ParseTab(menuTab));
        if (state == "lobby")
        {
            if (_args.TryGetValue("especie", out var sp)) Client.PickSpecies(sp);
            if (_args.TryGetValue("abrir-som", out var tabName)) OpenSettings(CurrentScreen, ParseTab(tabName));
            if (_args.ContainsKey("gravar"))
            {
                Voice.StartRecording();
                await ToSignal(GetTree().CreateTimer(2.2), SceneTreeTimer.SignalName.Timeout);
                Voice.StopRecording(Voice.RecordingThreshold);
            }
            if (_args.TryGetValue("iniciar", out var n))
            {
                int needed = int.Parse(n, CultureInfo.InvariantCulture);
                for (int i = 0; i < 3600 && (Client.Room?.Members.Count ?? 0) < needed; i++)
                    await ToSignal(GetTree(), SceneTree.SignalName.ProcessFrame);
                // Espera que os Animais tenham gravado o som (o servidor exige-o).
                for (int i = 0; i < 1200 && Client.Room != null && Client.Room.Members.Any(m => !m.HasRecording); i++)
                    await ToSignal(GetTree(), SceneTree.SignalName.ProcessFrame);
                for (int tries = 0; tries < 10 && Client.Room?.Phase == RoomPhase.Lobby; tries++)
                {
                    await ToSignal(GetTree().CreateTimer(1.0), SceneTreeTimer.SignalName.Timeout);
                    Client.StartMatch();
                    await ToSignal(GetTree().CreateTimer(1.0), SceneTreeTimer.SignalName.Timeout);
                }
            }
        }
        if (state == "jogo" && _args.ContainsKey("calar-no-jogo") && Voice.Mic is SimulatedMicSource sim)
            sim.Mode = SimulatedMicSource.Pattern.Silence;
        // Os pilotos automáticos arrancam uma vez e servem todas as rondas (o papel muda a cada ronda).
        if (state == "jogo" && _args.TryGetValue("cacar", out var huntMode) && _loops.Add("cacar")) _ = HuntLoop(huntMode);
        if (state == "jogo" && _args.ContainsKey("missoes") && _loops.Add("missoes")) _ = MissionLoop();
        if (state == "jogo" && _args.ContainsKey("rasteira") && _loops.Add("rasteira")) _ = TripLoop();
        if (state == "jogo" && _args.TryGetValue("cao", out var dogSec) && _loops.Add("cao")) _ = DogLoop(float.Parse(dogSec == "" ? "5" : dogSec, CultureInfo.InvariantCulture));
        if (state == "jogo" && CurrentScreen is NetworkGame ng)
        {
            ng.ForceMissionPanel = _args.ContainsKey("painel-missoes");
            ng.ActionShown += a => AutomationOnState("acao");
            ng.ToolEvent += e => AutomationOnState(e);
        }
        if (state == "jogo" && _args.TryGetValue("coco", out var every))
            _ = PoopLoop(float.TryParse(every, NumberStyles.Float, CultureInfo.InvariantCulture, out var e) ? Math.Max(0.5f, e) : 5f);
        if (state == "jogo" && _args.TryGetValue("medir-fps", out var fpsSec)) _ = MeasureFps(float.Parse(fpsSec == "" ? "10" : fpsSec, CultureInfo.InvariantCulture));
        if (state == "jogo" && HostedServer != null && _args.TryGetValue("desafio-em", out var dsec))
            _ = ForceChallengeAfter(float.Parse(dsec, CultureInfo.InvariantCulture));
        if (state == "jogo" && _args.TryGetValue("mover", out var mv))
        {
            for (int i = 0; i < 600 && (CurrentScreen as NetworkGame)?.Player == null && !((CurrentScreen as NetworkGame)?.IsSpectator ?? true); i++)
                await ToSignal(GetTree(), SceneTree.SignalName.ProcessFrame);
            if ((CurrentScreen as NetworkGame)?.Player is LocalPlayer lp)
            {
                var xy = mv.Split(',').Select(v => float.Parse(v, CultureInfo.InvariantCulture)).ToArray();
                lp.ScriptedMove = new Vector2(xy[0], xy[1]);
                lp.ScriptedRun = _args.ContainsKey("correr");
                if (_args.TryGetValue("mover-ate", out var stopAfter))
                {
                    await ToSignal(GetTree().CreateTimer(float.Parse(stopAfter, CultureInfo.InvariantCulture)), SceneTreeTimer.SignalName.Timeout);
                    if (GodotObject.IsInstanceValid(lp)) lp.ScriptedMove = Vector2.Zero;
                }
            }
        }
        if (_args.TryGetValue("captura-em", out var when) && when == state && _args.TryGetValue("screenshot", out var path))
        {
            if (_args.TryGetValue("captura-apos", out var secs))
                await ToSignal(GetTree().CreateTimer(float.Parse(secs, CultureInfo.InvariantCulture)), SceneTreeTimer.SignalName.Timeout);
            else
            {
                int frames = int.Parse(_args.GetValueOrDefault("frames", "120"), CultureInfo.InvariantCulture);
                for (int i = 0; i < frames; i++) await ToSignal(GetTree(), SceneTree.SignalName.ProcessFrame);
            }
            await ToSignal(RenderingServer.Singleton, RenderingServer.SignalName.FramePostDraw);
            GetViewport().GetTexture().GetImage()?.SavePng(path);
            GD.Print($"Captura: {path}");
        }
    }
}

internal static class MenuExtensions
{
    public static void SetStatusSafe(this MainMenu menu, string text)
    {
        if (menu?.Status != null) menu.Status.Text = text;
    }
}
