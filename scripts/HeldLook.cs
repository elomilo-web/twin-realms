using System.Text.Json;
using Godot;

namespace TwinRealms;

/// <summary>
/// Build mode (2026-12-05): what the hero holds for the chosen build hotbar slot. A block is a small cube in its own face textures (side
/// and top, real UVs so the texture does not swim), furniture its placed look shrunk to a hand size (small things at their real size).
/// Given to Avatar.ShowTool as a code tool ("code:held:blk:stone", "code:held:pl:pl_chair"), so the third-person hand holds it and the
/// first-person view model (FpTool.cs) copies it. Sizes: data/placeables.json "held".
/// </summary>
public static class HeldLook
{
    /// <summary>"blk:&lt;key&gt;" / "pl:&lt;mat&gt;" for a hotbar key, "" for nothing to hold (empty, a blueprint).</summary>
    public static string Key(string raw)
    {
        string mat = BuilderBox.MatOf(raw); if (mat == "") return "";
        return PlacedItems.ForItem(mat) != null ? "pl:" + mat : mat.StartsWith("blk_") ? "blk:" + mat[4..] : "";
    }
    /// <summary>The Avatar.CodeTools name for a held key (registered on first use).</summary>
    public static string Tool(string key)
    {
        string name = "code:held:" + key;
        if (!Avatar.CodeTools.ContainsKey(name)) { string k = key; Avatar.CodeTools[name] = () => Make(k); }
        return name;
    }
    static float H(string k, float d) => PlacedItems.Root.TryGetProperty("held", out var h) && h.ValueKind == JsonValueKind.Object ? JsonUtil.F(h, k, d) : d;
    static Vector3 HV(string k, Vector3 d)
    {
        if (!PlacedItems.Root.TryGetProperty("held", out var h) || h.ValueKind != JsonValueKind.Object || !h.TryGetProperty(k, out var e) || e.ValueKind != JsonValueKind.Array || e.GetArrayLength() < 3) return d;
        return new Vector3(e[0].GetSingle(), e[1].GetSingle(), e[2].GetSingle());
    }
    public static Vector3 FpBlockRot => HV("fpBlockRot", new Vector3(18, 38, 4));
    public static float FpLen => H("fpLen", .12f);

    /// <summary>The model, centred on the grip (plus held.at), marked "heldLook" for FpTool.</summary>
    public static Node3D Make(string key)
    {
        var root = new Node3D { Name = "HeldLook" }; root.SetMeta("heldLook", key);
        var at = HV("at", new Vector3(0, 0, -.06f));
        if (key.StartsWith("blk:") && Blocks.Exists(key[4..]))
        {
            float s = H("block", .22f); var cube = Cube(Blocks.Def(Blocks.Id(key[4..])), s); cube.Position = at; root.AddChild(cube);
            return root;
        }
        if (key.StartsWith("pl:") && PlacedItems.ForItem(key[3..]) is { } pd)
        {
            var look = PlacedItems.Look(new PlacedSave { Kind = "pl", Pl = pd.Id, Mat = key[3..] }, true, out var local);
            float longest = Mathf.Max(local.Size.X, Mathf.Max(local.Size.Y, local.Size.Z)), want = pd.Small ? longest : Mathf.Min(longest, H("furniture", .36f));
            float k = want / Mathf.Max(.001f, longest);
            look.Scale = Vector3.One * k; look.Position = at - local.GetCenter() * k;
            root.AddChild(look);
        }
        return root;
    }
    /// <summary>A cube of side s in a block's side texture with its top texture on top (the bottom too for most blocks).</summary>
    public static Node3D Cube(BlockDef d, float s)
    {
        var n = new Node3D { Name = "Cube" };
        Material Face(Blocks.Face f, Vector3 uvScale)
        {
            var src = Blocks.Material(d, f) as BaseMaterial3D;
            if (src == null) return new StandardMaterial3D { AlbedoColor = Blocks.Tint(d), Roughness = .85f };
            var m = (BaseMaterial3D)src.Duplicate();
            m.Uv1Triplanar = false; m.Uv1WorldTriplanar = false; m.Uv1Scale = uvScale; m.Uv1Offset = Vector3.Zero; m.VertexColorUseAsAlbedo = false;
            return m;
        }
        // BoxMesh lays its six faces out 3 x 2 on the texture: scaled 3 x 2, every face shows the whole tile
        n.AddChild(new MeshInstance3D { Mesh = new BoxMesh { Size = Vector3.One * s }, MaterialOverride = Face(Blocks.Face.Side, new Vector3(3, 2, 1)) });
        n.AddChild(new MeshInstance3D { Mesh = new PlaneMesh { Size = Vector2.One * s }, Position = Vector3.Up * (s * .5f + .0015f), MaterialOverride = Face(Blocks.Face.Top, Vector3.One) });
        return n;
    }
}
