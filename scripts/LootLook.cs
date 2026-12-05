using System.Text.Json;
using Godot;

namespace TwinRealms;

/// <summary>
/// The look of a drop on the ground (data/loot_drop.json): its menu picture (ItemPreview) on a camera-facing sprite that bobs and slowly
/// turns like a card, a soft halo in its rarity colour behind it and a glowing ring on the ground under it. Until the picture is ready
/// the old small glowing shape (Fallback) shows; with no picture (gold, the online server) it stays.
/// </summary>
public partial class LootLook : Node3D
{
    static bool _cfg, _on = true; static float _size = .62f, _height = .18f, _bob = .05f, _bobSpeed = 2.2f, _spin = .45f, _spinSpeed = 1.3f;
    static float _haloSize = 1.45f, _haloA = .55f, _ringR = .42f, _ringW = .07f, _ringA = .75f, _ringPulse = 2.5f, _light = .6f; static int _ringMin;
    static void Cfg()
    {
        if (_cfg) return; _cfg = true;
        if (!FileAccess.FileExists("res://data/loot_drop.json")) return;
        using var doc = JsonUtil.Load("res://data/loot_drop.json"); var r = doc.RootElement;
        _on = !(r.TryGetProperty("picture", out var p) && p.ValueKind == JsonValueKind.False);
        _size = JsonUtil.F(r, "size", _size); _height = JsonUtil.F(r, "height", _height); _bob = JsonUtil.F(r, "bob", _bob); _bobSpeed = JsonUtil.F(r, "bobSpeed", _bobSpeed);
        _spin = Mathf.Clamp(JsonUtil.F(r, "spin", _spin), 0f, 1f); _spinSpeed = JsonUtil.F(r, "spinSpeed", _spinSpeed); _light = JsonUtil.F(r, "light", _light);
        if (r.TryGetProperty("halo", out var h) && h.ValueKind == JsonValueKind.Object) { _haloSize = JsonUtil.F(h, "size", _haloSize); _haloA = JsonUtil.F(h, "alpha", _haloA); }
        if (r.TryGetProperty("ring", out var g) && g.ValueKind == JsonValueKind.Object) { _ringR = JsonUtil.F(g, "radius", _ringR); _ringW = JsonUtil.F(g, "width", _ringW); _ringA = JsonUtil.F(g, "alpha", _ringA); _ringPulse = JsonUtil.F(g, "pulse", _ringPulse); _ringMin = (int)JsonUtil.F(g, "minRarity", _ringMin); }
    }
    /// <summary>The small light's energy (Loot.cs).</summary>
    public static float LightEnergy { get { Cfg(); return _light; } }

    public string Key = ""; public Color Col = Colors.White; public int Rar; public bool Ring = true;
    public Node3D? Fallback;   // the glowing shape shown until the picture is ready
    Sprite3D? _pic, _halo; StandardMaterial3D? _ringMat; float _t; bool _done;
    static GradientTexture2D? _haloTex;

    /// <summary>Adds the look to a drop. key = its ItemPreview key ("" = none: the fallback shape stays).</summary>
    public static LootLook Add(Node3D drop, string key, Color col, int rar, Node3D? fallback)
    {
        Cfg();
        var l = new LootLook { Name = "Look", Key = _on && ItemPreview.Enabled ? key : "", Col = col, Rar = rar, Fallback = fallback, Ring = rar >= _ringMin };
        drop.AddChild(l); return l;
    }

    public override void _Ready()
    {
        _t = GD.Randf() * 10f;
        if (Key == "") { _done = true; SetProcess(false); return; }
        // the ground ring (the drop floats about 0.45 m up): a flat torus in the rarity colour, added light
        if (Ring)
        {
            _ringMat = new StandardMaterial3D { ShadingMode = BaseMaterial3D.ShadingModeEnum.Unshaded, Transparency = BaseMaterial3D.TransparencyEnum.Alpha, BlendMode = BaseMaterial3D.BlendModeEnum.Add, CullMode = BaseMaterial3D.CullModeEnum.Disabled, AlbedoColor = Col with { A = _ringA } };
            AddChild(new MeshInstance3D { Mesh = new TorusMesh { InnerRadius = _ringR - _ringW / 2f, OuterRadius = _ringR + _ringW / 2f, Rings = 32, RingSegments = 6 }, MaterialOverride = _ringMat, Position = new Vector3(0, -.4f, 0), Scale = new Vector3(1, .3f, 1), CastShadow = GeometryInstance3D.ShadowCastingSetting.Off });
            var pool = new StandardMaterial3D { ShadingMode = BaseMaterial3D.ShadingModeEnum.Unshaded, Transparency = BaseMaterial3D.TransparencyEnum.Alpha, BlendMode = BaseMaterial3D.BlendModeEnum.Add, CullMode = BaseMaterial3D.CullModeEnum.Disabled, AlbedoColor = Col with { A = _ringA * .5f }, AlbedoTexture = HaloTex() };
            AddChild(new MeshInstance3D { Mesh = new PlaneMesh { Size = Vector2.One * (_ringR * 2.6f) }, MaterialOverride = pool, Position = new Vector3(0, -.41f, 0), CastShadow = GeometryInstance3D.ShadowCastingSetting.Off });
        }
        Try();
    }

    static GradientTexture2D HaloTex()
    {
        if (_haloTex != null) return _haloTex;
        var gr = new Gradient { Offsets = new[] { 0f, .45f, 1f }, Colors = new[] { new Color(1, 1, 1, 1), new Color(1, 1, 1, .35f), new Color(1, 1, 1, 0) } };
        return _haloTex = new GradientTexture2D { Gradient = gr, Fill = GradientTexture2D.FillEnum.Radial, FillFrom = new Vector2(.5f, .5f), FillTo = new Vector2(1f, .5f), Width = 64, Height = 64 };
    }

    /// <summary>The picture is ready: the sprite and halo go up, the fallback shape goes.</summary>
    void Try()
    {
        if (_done) return;
        var tex = ItemPreview.Tex(Key);
        if (tex == null) { if (ItemPreview.IsDone(Key)) _done = true; return; }   // known to have no picture: the fallback stays
        _done = true;
        float px = _size / Mathf.Max(1, tex.GetHeight());
        _halo = new Sprite3D { Texture = HaloTex(), Billboard = BaseMaterial3D.BillboardModeEnum.Enabled, Shaded = false, PixelSize = _size * _haloSize / 64f, Modulate = Col.Lightened(.25f) with { A = _haloA }, RenderPriority = 0, CastShadow = GeometryInstance3D.ShadowCastingSetting.Off, Position = new Vector3(0, _height, 0) };
        _pic = new Sprite3D { Texture = tex, Billboard = BaseMaterial3D.BillboardModeEnum.Enabled, Shaded = false, PixelSize = px, TextureFilter = BaseMaterial3D.TextureFilterEnum.Linear, RenderPriority = 1, CastShadow = GeometryInstance3D.ShadowCastingSetting.Off, Position = new Vector3(0, _height, 0) };
        AddChild(_halo); AddChild(_pic);
        if (Fallback != null && IsInstanceValid(Fallback)) Fallback.Visible = false;
    }

    public override void _Process(double delta)
    {
        if (!_done) Try();
        _t += (float)delta;
        if (_pic != null)
        {
            float y = _height + Mathf.Sin(_t * _bobSpeed) * _bob;
            _pic.Position = new Vector3(0, y, 0); _halo!.Position = new Vector3(0, y, -.01f);
            float turn = Mathf.Abs(Mathf.Cos(_t * _spinSpeed)); _pic.Scale = new Vector3(Mathf.Lerp(1f, Mathf.Max(turn, .08f), _spin), 1, 1);
            _halo.Modulate = _halo.Modulate with { A = _haloA * (.8f + .2f * Mathf.Sin(_t * _ringPulse)) };
        }
        if (_ringMat != null) _ringMat.AlbedoColor = Col with { A = _ringA * (.7f + .3f * Mathf.Sin(_t * _ringPulse)) };
    }
}
