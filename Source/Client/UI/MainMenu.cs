using System;
using System.Linq;
using Godot;
using QuemMuge.Client.Net;

namespace QuemMuge.Client.UI;

/// <summary>
/// Menu principal: nome do jogador, alojar uma sala (partida rápida ou personalizada),
/// entrar com código (procura na rede) ou por IP, e lista das salas públicas encontradas.
/// </summary>
public partial class MainMenu : Control
{
    public LineEdit NameEdit { get; private set; }
    public LineEdit RoomNameEdit { get; private set; }
    public CheckBox PublicCheck { get; private set; }
    public LineEdit CodeEdit { get; private set; }
    public LineEdit AddressEdit { get; private set; }
    public Label Status { get; private set; }
    public Label ServerInfo { get; private set; }
    public ItemList RoomsList { get; private set; }

    public event Action<bool> HostRequested;          // custom?
    public event Action JoinRequested;                 // código e/ou IP
    public event Action<FoundRoom> JoinFoundRequested; // sala da lista
    public event Action RefreshRequested;
    public event Action SandboxRequested;
    public event Action StopServerRequested;
    public event Action AudioSettingsRequested;

    private FoundRoom[] _rooms = Array.Empty<FoundRoom>();
    private Button _stopServer;

    public override void _Ready()
    {
        SetAnchorsPreset(LayoutPreset.FullRect);
        var bg = new ColorRect { Color = new Color(0.12f, 0.17f, 0.12f) };
        bg.SetAnchorsPreset(LayoutPreset.FullRect);
        AddChild(bg);

        var center = new CenterContainer();
        center.SetAnchorsPreset(LayoutPreset.FullRect);
        AddChild(center);
        var root = new VBoxContainer { CustomMinimumSize = new Vector2(860, 0) };
        root.AddThemeConstantOverride("separation", 10);
        center.AddChild(root);

        var title = new Label { Text = "Quem Muge?", HorizontalAlignment = HorizontalAlignment.Center };
        title.AddThemeFontSizeOverride("font_size", 48);
        root.AddChild(title);

        var nameRow = new HBoxContainer();
        nameRow.AddChild(new Label { Text = "O teu nome:", CustomMinimumSize = new Vector2(120, 0) });
        NameEdit = new LineEdit { MaxLength = 20, CustomMinimumSize = new Vector2(260, 0) };
        nameRow.AddChild(NameEdit);
        root.AddChild(nameRow);

        var columns = new HBoxContainer();
        columns.AddThemeConstantOverride("separation", 16);
        root.AddChild(columns);

        // --- Alojar ---
        var host = Section(columns, "Alojar uma sala");
        host.AddChild(new Label { Text = "Nome da sala:" });
        RoomNameEdit = new LineEdit { MaxLength = 32 };
        host.AddChild(RoomNameEdit);
        PublicCheck = new CheckBox { Text = "Sala pública (aparece na lista)", ButtonPressed = true };
        host.AddChild(PublicCheck);
        var quick = new Button { Text = "Partida rápida (predefinições)" };
        quick.Pressed += () => HostRequested?.Invoke(false);
        host.AddChild(quick);
        var custom = new Button { Text = "Partida personalizada" };
        custom.Pressed += () => HostRequested?.Invoke(true);
        host.AddChild(custom);
        ServerInfo = new Label { AutowrapMode = TextServer.AutowrapMode.WordSmart, CustomMinimumSize = new Vector2(380, 0) };
        host.AddChild(ServerInfo);
        _stopServer = new Button { Text = "Fechar o meu servidor", Visible = false };
        _stopServer.Pressed += () => StopServerRequested?.Invoke();
        host.AddChild(_stopServer);

        // --- Entrar ---
        var join = Section(columns, "Entrar numa sala");
        join.AddChild(new Label { Text = "Código da sala:" });
        CodeEdit = new LineEdit { MaxLength = 8, PlaceholderText = "ex.: K7QF2M" };
        join.AddChild(CodeEdit);
        join.AddChild(new Label { Text = "Ligar por IP (opcional):" });
        AddressEdit = new LineEdit { PlaceholderText = "ex.: 25.12.34.56 ou 25.12.34.56:47810" };
        join.AddChild(AddressEdit);
        var joinBtn = new Button { Text = "Entrar" };
        joinBtn.Pressed += () => JoinRequested?.Invoke();
        join.AddChild(joinBtn);
        CodeEdit.TextSubmitted += _ => JoinRequested?.Invoke();
        AddressEdit.TextSubmitted += _ => JoinRequested?.Invoke();

        join.AddChild(new Label { Text = "Salas públicas na rede (LAN / Hamachi / Radmin / ZeroTier):" });
        RoomsList = new ItemList { CustomMinimumSize = new Vector2(380, 150) };
        RoomsList.ItemActivated += i => { if (i < _rooms.Length) JoinFoundRequested?.Invoke(_rooms[i]); };
        join.AddChild(RoomsList);
        var listButtons = new HBoxContainer();
        var joinSel = new Button { Text = "Entrar na selecionada" };
        joinSel.Pressed += () =>
        {
            var sel = RoomsList.GetSelectedItems();
            if (sel.Length > 0 && sel[0] < _rooms.Length) JoinFoundRequested?.Invoke(_rooms[sel[0]]);
        };
        listButtons.AddChild(joinSel);
        var refresh = new Button { Text = "Atualizar" };
        refresh.Pressed += () => RefreshRequested?.Invoke();
        listButtons.AddChild(refresh);
        join.AddChild(listButtons);

        Status = new Label { HorizontalAlignment = HorizontalAlignment.Center, AutowrapMode = TextServer.AutowrapMode.WordSmart };
        Status.AddThemeColorOverride("font_color", new Color(1, 0.8f, 0.5f));
        root.AddChild(Status);

        var extra = new HBoxContainer();
        var sandbox = new Button { Text = "Modo de teste sozinho (sem rede)" };
        sandbox.Pressed += () => SandboxRequested?.Invoke();
        extra.AddChild(sandbox);
        var audio = new Button { Text = "Definições de som e microfone" };
        audio.Pressed += () => AudioSettingsRequested?.Invoke();
        extra.AddChild(audio);
        root.AddChild(extra);
    }

    private static VBoxContainer Section(Container parent, string title)
    {
        var panel = new PanelContainer { SizeFlagsHorizontal = SizeFlags.ExpandFill };
        var box = new VBoxContainer();
        box.AddThemeConstantOverride("separation", 6);
        panel.AddChild(box);
        var t = new Label { Text = title };
        t.AddThemeFontSizeOverride("font_size", 20);
        box.AddChild(t);
        parent.AddChild(panel);
        return box;
    }

    public void SetRooms(System.Collections.Generic.IEnumerable<FoundRoom> rooms)
    {
        var sorted = rooms.Where(r => r.Room.Public).OrderBy(r => r.Room.Name).ToArray();
        string selectedKey = RoomsList.GetSelectedItems().Length > 0 && RoomsList.GetSelectedItems()[0] < _rooms.Length
            ? _rooms[RoomsList.GetSelectedItems()[0]].Room.Code : null;
        _rooms = sorted;
        RoomsList.Clear();
        foreach (var r in sorted)
        {
            int i = RoomsList.AddItem($"{r.Room.Name}  ·  {r.Room.Players}/{r.Room.Max} jogadores  ·  {(r.Room.Playing ? "a jogar" : "no lobby")}  ·  {r.ServerName} ({r.Address})");
            if (r.Room.Code == selectedKey) RoomsList.Select(i);
        }
        if (sorted.Length == 0) RoomsList.AddItem("(nenhuma sala pública encontrada)", null, false);
    }

    public void SetServerInfo(string text, bool running)
    {
        ServerInfo.Text = text;
        _stopServer.Visible = running;
    }
}
