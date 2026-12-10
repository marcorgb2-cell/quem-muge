using Godot;

namespace QuemMuge.Client.World;

/// <summary>Luz que tremeluz (lume da lareira, lanternas).</summary>
public partial class LightFlicker : OmniLight3D
{
    public float BaseEnergy { get; set; } = 1f;
    public float Amount { get; set; } = 0.15f;
    private float _t;

    public override void _Ready() => _t = (float)GD.RandRange(0.0, 10.0);

    public override void _Process(double delta)
    {
        _t += (float)delta;
        float n = Mathf.Sin(_t * 7.3f) * 0.6f + Mathf.Sin(_t * 3.1f + 1.3f) * 0.4f;
        LightEnergy = BaseEnergy * (1f + Amount * n);
    }
}
