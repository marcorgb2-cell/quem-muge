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
    public event Action<SettingsTab> SettingsRequested;

    private FoundRoom[] _rooms = Array.Empty<FoundRoom>();
    private Button _stopServer;

    public override void _Ready()
    {
        SetAnchorsAndOffsetsPreset(LayoutPreset.FullRect);
        if (!OS.GetCmdlineUserArgs().Contains("--qm-sem-fundo")) AddChild(new MenuBackdrop());
        else AddChild(new ColorRect { Color = new Color(0.1f, 0.14f, 0.11f), AnchorRight = 1, AnchorBottom = 1 });

        var center = new CenterContainer();
        center.SetAnchorsAndOffsetsPreset(LayoutPreset.FullRect);
        AddChild(center);
        var root = new VBoxContainer { CustomMinimumSize = new Vector2(980, 0) };
        root.AddThemeConstantOverride("separation", 12);
        center.AddChild(root);

        var title = new Label { Text = "Quem Muge?", HorizontalAlignment = HorizontalAlignment.Center };
        title.AddThemeFontSizeOverride("font_size", 72);
        title.AddThemeColorOverride("font_color", UiTheme.Gold);
        title.AddThemeColorOverride("font_outline_color", new Color(0.1f, 0.07f, 0.02f));
        title.AddThemeConstantOverride("outline_size", 14);
        root.AddChild(title);
        var sub = new Label { Text = "Esconde-te entre os animais… ou descobre quem está a fingir.", HorizontalAlignment = HorizontalAlignment.Center };
        sub.AddThemeColorOverride("font_outline_color", Colors.Black);
        sub.AddThemeConstantOverride("outline_size", 6);
        root.AddChild(sub);

        var nameCard = UiTheme.Card();
        var nameRow = new HBoxContainer();
        nameRow.AddThemeConstantOverride("separation", 10);
        nameRow.AddChild(new Label { Text = "O teu nome:" });
        NameEdit = new LineEdit { MaxLength = 20, CustomMinimumSize = new Vector2(280, 0) };
        nameRow.AddChild(NameEdit);
        nameRow.AddChild(new Control { SizeFlagsHorizontal = SizeFlags.ExpandFill });
        var settingsBtn = new Button { Text = "Definições" , TooltipText = "Som, microfone, volume dos jogadores, gráficos e controlos" };
        settingsBtn.Pressed += () => SettingsRequested?.Invoke(SettingsTab.Som);
        nameRow.AddChild(settingsBtn);
        var sandbox = new Button { Text = "Treinar sozinho", TooltipText = "Modo de teste sem rede: experimenta o Caçador e os animais" };
        sandbox.Pressed += () => SandboxRequested?.Invoke();
        nameRow.AddChild(sandbox);
        var quit = new Button { Text = "Sair do jogo", TooltipText = "Fecha o jogo (se estiveres a alojar um servidor, ele também fecha)" };
        quit.Pressed += () =>
        {
            // Igual a fechar a janela: o jogo guarda o perfil e fecha o servidor como de costume.
            GetTree().Root.PropagateNotification((int)NotificationWMCloseRequest);
            GetTree().Quit();
        };
        nameRow.AddChild(quit);
        nameCard.AddChild(nameRow);
        root.AddChild(nameCard);

        var columns = new HBoxContainer();
        columns.AddThemeConstantOverride("separation", 14);
        root.AddChild(columns);

        // --- Alojar ---
        var host = Section(columns, "Alojar uma sala", "O teu PC fica como servidor; os amigos entram pela rede (LAN, Hamachi, Radmin ou ZeroTier).");
        host.AddChild(new Label { Text = "Nome da sala:" });
        RoomNameEdit = new LineEdit { MaxLength = 32 };
        host.AddChild(RoomNameEdit);
        PublicCheck = new CheckBox { Text = "Sala pública (aparece na lista)", ButtonPressed = true };
        host.AddChild(PublicCheck);
        var quick = new Button { Text = "Partida rápida  (predefinições)", CustomMinimumSize = new Vector2(0, 40) };
        quick.Pressed += () => HostRequested?.Invoke(false);
        host.AddChild(quick);
        var custom = new Button { Text = "Partida personalizada", CustomMinimumSize = new Vector2(0, 40) };
        custom.Pressed += () => HostRequested?.Invoke(true);
        host.AddChild(custom);
        ServerInfo = UiTheme.Hint("", 400);
        host.AddChild(ServerInfo);
        _stopServer = new Button { Text = "Fechar o meu servidor", Visible = false };
        _stopServer.Pressed += () => StopServerRequested?.Invoke();
        host.AddChild(_stopServer);

        // --- Entrar ---
        var join = Section(columns, "Entrar numa sala", "Escreve o código que o anfitrião te deu ou escolhe uma sala da lista.");
        var codeRow = new HBoxContainer();
        CodeEdit = new LineEdit { MaxLength = 8, PlaceholderText = "Código, ex.: K7QF2M", SizeFlagsHorizontal = SizeFlags.ExpandFill };
        codeRow.AddChild(CodeEdit);
        var joinBtn = new Button { Text = "Entrar", CustomMinimumSize = new Vector2(110, 0) };
        joinBtn.Pressed += () => JoinRequested?.Invoke();
        codeRow.AddChild(joinBtn);
        join.AddChild(codeRow);
        AddressEdit = new LineEdit { PlaceholderText = "Ligar por IP (opcional), ex.: 25.12.34.56" };
        join.AddChild(AddressEdit);
        CodeEdit.TextSubmitted += _ => JoinRequested?.Invoke();
        AddressEdit.TextSubmitted += _ => JoinRequested?.Invoke();

        join.AddChild(new Label { Text = "Salas públicas na rede:" });
        RoomsList = new ItemList { CustomMinimumSize = new Vector2(400, 150) };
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
        Status.AddThemeColorOverride("font_outline_color", Colors.Black);
        Status.AddThemeConstantOverride("outline_size", 6);
        root.AddChild(Status);

        var version = new Label { Text = "v" + (string)ProjectSettings.GetSetting("application/config/version", ""), Modulate = new Color(1, 1, 1, 0.6f) };
        version.SetAnchorsPreset(LayoutPreset.BottomRight);
        version.Position = new Vector2(-90, -30);
        AddChild(version);
    }

    private static VBoxContainer Section(Container parent, string title, string hint)
    {
        var panel = UiTheme.Card();
        panel.SizeFlagsHorizontal = SizeFlags.ExpandFill;
        var box = new VBoxContainer();
        box.AddThemeConstantOverride("separation", 8);
        panel.AddChild(box);
        box.AddChild(UiTheme.Title(title, 22));
        box.AddChild(UiTheme.Hint(hint, 380));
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
