using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Threading.Tasks;
using Godot;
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
/// --qm-screenshot=&lt;png&gt;, --qm-sair-apos=&lt;segundos&gt;.
/// </summary>
public partial class App : Node
{
    public GameClient Client { get; private set; }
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
        _args = OS.GetCmdlineUserArgs().Where(a => a.StartsWith("--qm-"))
            .Select(a => a[5..].Split('=', 2)).ToDictionary(p => p[0], p => p.Length > 1 ? p[1] : "");
        if (_args.TryGetValue("perfil", out var prof)) Profile.OverridePath = prof;
        Profile = Profile.Load();
        if (_args.TryGetValue("nome", out var nm)) Profile.Name = nm;

        InputSetup.Ensure();
        Client = new GameClient { Name = "Cliente" };
        AddChild(Client);
        Client.Connected += () => { var a = _onConnected; _onConnected = null; a?.Invoke(); };
        Client.ConnectionFailed += msg => ShowMenu(msg);
        Client.RoomChanged += OnRoomChanged;
        Client.RoomLeft += why => ShowMenu(string.IsNullOrEmpty(why) ? "" : why);
        Client.ErrorReceived += msg => { if (_menu != null) _menu.Status.Text = msg; };
        _browser = new LanBrowser();
        ShowMenu("");
        RunAutomation();
    }

    public override void _ExitTree()
    {
        _browser?.Dispose();
        Profile?.Save();
    }

    public override void _Process(double delta)
    {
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
        if (CurrentScreen != null) { RemoveChild(CurrentScreen); CurrentScreen.QueueFree(); }
        CurrentScreen = screen;
        _menu = screen as MainMenu;
        AddChild(screen);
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
            _browser.Query();
        }
        Input.MouseMode = Input.MouseModeEnum.Visible;
        _menu.Status.Text = message ?? "";
    }

    private void OnRoomChanged()
    {
        var room = Client.Room;
        if (room == null) return;
        if (room.Phase == RoomPhase.Playing)
        {
            if (CurrentScreen is NetworkGame g && g.Client.Room?.MatchId == _shownMatch) return;
            _shownMatch = room.MatchId;
            var game = new NetworkGame(Client);
            game.LeaveRequested += LeaveRoom;
            SetScreen(game);
            AutomationOnState("jogo");
        }
        else if (CurrentScreen is not LobbyScreen)
        {
            var lobby = new LobbyScreen(Client) { Name = "Lobby", HostAddresses = HostAddressText() };
            lobby.LeaveRequested += LeaveRoom;
            SetScreen(lobby);
            AutomationOnState("lobby");
        }
    }

    private int _shownMatch = -1;

    private void LeaveRoom()
    {
        Client.LeaveRoom();
        Client.Disconnect();
        ShowMenu("Saíste da sala.");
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

    private async Task QuitAfter(float seconds)
    {
        await ToSignal(GetTree().CreateTimer(seconds), SceneTreeTimer.SignalName.Timeout);
        GetTree().Quit();
    }

    private readonly HashSet<string> _automationDone = new();

    private async void AutomationOnState(string state)
    {
        if (!_automationDone.Add(state)) return;
        if (state == "lobby")
        {
            if (_args.TryGetValue("especie", out var sp)) Client.PickSpecies(sp);
            if (_args.TryGetValue("iniciar", out var n))
            {
                int needed = int.Parse(n, CultureInfo.InvariantCulture);
                for (int i = 0; i < 3600 && (Client.Room?.Members.Count ?? 0) < needed; i++)
                    await ToSignal(GetTree(), SceneTree.SignalName.ProcessFrame);
                await ToSignal(GetTree().CreateTimer(1.0), SceneTreeTimer.SignalName.Timeout);
                Client.StartMatch();
            }
        }
        if (state == "jogo" && _args.TryGetValue("mover", out var mv))
        {
            for (int i = 0; i < 600 && (CurrentScreen as NetworkGame)?.Player == null && !((CurrentScreen as NetworkGame)?.IsSpectator ?? true); i++)
                await ToSignal(GetTree(), SceneTree.SignalName.ProcessFrame);
            if ((CurrentScreen as NetworkGame)?.Player is LocalPlayer lp)
            {
                var xy = mv.Split(',').Select(v => float.Parse(v, CultureInfo.InvariantCulture)).ToArray();
                lp.ScriptedMove = new Vector2(xy[0], xy[1]);
                lp.ScriptedRun = _args.ContainsKey("correr");
            }
        }
        if (_args.TryGetValue("captura-em", out var when) && when == state && _args.TryGetValue("screenshot", out var path))
        {
            int frames = int.Parse(_args.GetValueOrDefault("frames", "120"), CultureInfo.InvariantCulture);
            for (int i = 0; i < frames; i++) await ToSignal(GetTree(), SceneTree.SignalName.ProcessFrame);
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
