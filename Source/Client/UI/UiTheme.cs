using Godot;

namespace QuemMuge.Client.UI;

/// <summary>
/// Aspeto comum de toda a interface (cores de "campo": verdes escuros, madeira e dourado).
/// Altera o tema predefinido do Godot uma vez no arranque, por isso todos os ecrãs, painéis e
/// janelas (incluindo os que estão em CanvasLayers) ficam iguais sem código repetido.
/// </summary>
public static class UiTheme
{
    public static readonly Color Gold = new(1f, 0.85f, 0.45f);
    public static readonly Color Text = new(0.93f, 0.94f, 0.9f);
    public static readonly Color Muted = new(0.72f, 0.76f, 0.7f);
    public static readonly Color Panel = new(0.09f, 0.12f, 0.1f, 0.9f);
    public static readonly Color PanelLight = new(0.14f, 0.18f, 0.15f, 0.94f);
    public static readonly Color Accent = new(0.35f, 0.62f, 0.32f);
    public static readonly Color AnimalColor = new(0.55f, 0.9f, 0.5f);
    public static readonly Color HunterColor = new(1f, 0.6f, 0.4f);
    public static readonly Color Danger = new(1f, 0.45f, 0.35f);

    private static bool _applied;

    public static void Apply()
    {
        if (_applied) return;
        _applied = true;
        var t = ThemeDB.GetDefaultTheme();
        t.DefaultFontSize = 17;

        t.SetStylebox("normal", "Button", Box(new Color(0.2f, 0.27f, 0.2f), new Color(0.32f, 0.42f, 0.3f)));
        t.SetStylebox("hover", "Button", Box(new Color(0.27f, 0.37f, 0.26f), new Color(0.5f, 0.62f, 0.4f)));
        t.SetStylebox("pressed", "Button", Box(new Color(0.33f, 0.47f, 0.28f), Gold));
        t.SetStylebox("disabled", "Button", Box(new Color(0.15f, 0.17f, 0.15f, 0.8f), new Color(0.22f, 0.25f, 0.22f)));
        t.SetStylebox("focus", "Button", Outline(new Color(Gold, 0.7f)));
        t.SetColor("font_color", "Button", Text);
        t.SetColor("font_hover_color", "Button", Colors.White);
        t.SetColor("font_pressed_color", "Button", Gold);
        t.SetColor("font_disabled_color", "Button", new Color(0.55f, 0.58f, 0.55f));
        foreach (var type in new[] { "OptionButton", "MenuButton" })
        {
            t.SetStylebox("normal", type, Box(new Color(0.16f, 0.21f, 0.17f), new Color(0.3f, 0.38f, 0.29f)));
            t.SetStylebox("hover", type, Box(new Color(0.22f, 0.29f, 0.22f), new Color(0.5f, 0.62f, 0.4f)));
            t.SetStylebox("pressed", type, Box(new Color(0.25f, 0.33f, 0.24f), Gold));
            t.SetStylebox("disabled", type, Box(new Color(0.13f, 0.15f, 0.13f, 0.8f), new Color(0.2f, 0.23f, 0.2f)));
        }
        var edit = Box(new Color(0.06f, 0.08f, 0.07f, 0.95f), new Color(0.3f, 0.38f, 0.29f));
        t.SetStylebox("normal", "LineEdit", edit);
        t.SetStylebox("focus", "LineEdit", Outline(Gold));
        t.SetStylebox("read_only", "LineEdit", Box(new Color(0.1f, 0.12f, 0.1f, 0.9f), new Color(0.2f, 0.23f, 0.2f)));
        t.SetStylebox("normal", "SpinBox", edit);
        t.SetStylebox("panel", "PanelContainer", Box(Panel, new Color(0.25f, 0.32f, 0.24f), 10, 12));
        t.SetStylebox("panel", "TabContainer", Box(PanelLight, new Color(0.25f, 0.32f, 0.24f), 8, 14));
        t.SetStylebox("tab_selected", "TabContainer", Box(new Color(0.24f, 0.33f, 0.22f), Gold, 6, 8));
        t.SetStylebox("tab_unselected", "TabContainer", Box(new Color(0.12f, 0.15f, 0.12f), new Color(0.25f, 0.3f, 0.24f), 6, 8));
        t.SetStylebox("tab_hovered", "TabContainer", Box(new Color(0.18f, 0.24f, 0.17f), new Color(0.45f, 0.55f, 0.38f), 6, 8));
        t.SetColor("font_selected_color", "TabContainer", Gold);
        t.SetStylebox("panel", "ItemList", Box(new Color(0.06f, 0.08f, 0.07f, 0.92f), new Color(0.25f, 0.32f, 0.24f)));
        t.SetStylebox("selected", "ItemList", Box(new Color(0.27f, 0.4f, 0.24f), new Color(0.27f, 0.4f, 0.24f), 4, 2));
        t.SetStylebox("selected_focus", "ItemList", Box(new Color(0.3f, 0.45f, 0.26f), Gold, 4, 2));
        t.SetStylebox("panel", "TooltipPanel", Box(new Color(0.05f, 0.06f, 0.05f, 0.96f), Gold, 6, 8));
        t.SetStylebox("slider", "HSlider", Box(new Color(0.08f, 0.1f, 0.08f), new Color(0.3f, 0.38f, 0.29f), 4, 2));
        t.SetStylebox("grabber_area", "HSlider", Box(Accent, Accent, 4, 2));
        t.SetStylebox("grabber_area_highlight", "HSlider", Box(new Color(0.45f, 0.75f, 0.4f), new Color(0.45f, 0.75f, 0.4f), 4, 2));
        t.SetColor("font_color", "Label", Text);
        t.SetColor("font_color", "CheckBox", Text);
        t.SetColor("font_hover_color", "CheckBox", Colors.White);
        t.SetStylebox("background", "ProgressBar", Box(new Color(0.06f, 0.08f, 0.07f), new Color(0.25f, 0.3f, 0.24f), 4, 0));
        t.SetStylebox("fill", "ProgressBar", Box(Accent, Accent, 4, 0));
    }

    public static StyleBoxFlat Box(Color bg, Color border, int radius = 6, int margin = 8)
    {
        var s = new StyleBoxFlat { BgColor = bg, BorderColor = border };
        s.SetBorderWidthAll(1);
        s.SetCornerRadiusAll(radius);
        s.ContentMarginLeft = s.ContentMarginRight = margin + 4;
        s.ContentMarginTop = s.ContentMarginBottom = margin * 0.6f;
        return s;
    }

    private static StyleBoxFlat Outline(Color c)
    {
        var s = new StyleBoxFlat { DrawCenter = false, BorderColor = c };
        s.SetBorderWidthAll(2);
        s.SetCornerRadiusAll(6);
        return s;
    }

    /// <summary>Título de secção (dourado).</summary>
    public static Label Title(string text, int size = 18)
    {
        var l = new Label { Text = text };
        l.AddThemeFontSizeOverride("font_size", size);
        l.AddThemeColorOverride("font_color", Gold);
        return l;
    }

    /// <summary>Texto secundário (mais pequeno e esbatido).</summary>
    public static Label Hint(string text, float minWidth = 0)
    {
        var l = new Label { Text = text, AutowrapMode = TextServer.AutowrapMode.WordSmart };
        if (minWidth > 0) l.CustomMinimumSize = new Vector2(minWidth, 0);
        l.AddThemeColorOverride("font_color", Muted);
        l.AddThemeFontSizeOverride("font_size", 15);
        return l;
    }

    /// <summary>Painel com fundo próprio (para usar por cima do fundo 3D).</summary>
    public static PanelContainer Card(Color? bg = null, int margin = 14)
    {
        var p = new PanelContainer();
        p.AddThemeStyleboxOverride("panel", Box(bg ?? Panel, new Color(0.28f, 0.36f, 0.27f), 10, margin));
        return p;
    }

    /// <summary>Etiqueta colorida pequena (ex.: "Caçador", "Animal").</summary>
    public static PanelContainer Badge(string text, Color color)
    {
        var p = new PanelContainer();
        p.AddThemeStyleboxOverride("panel", Box(new Color(color, 0.22f), color, 8, 2));
        var l = new Label { Text = text };
        l.AddThemeColorOverride("font_color", color);
        l.AddThemeFontSizeOverride("font_size", 14);
        p.AddChild(l);
        return p;
    }
}
