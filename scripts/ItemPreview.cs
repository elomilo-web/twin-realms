using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json;
using Godot;

namespace TwinRealms;

/// <summary>
/// Item pictures for the menus (data/item_preview.json). Each item's real look is rendered once by an off-screen SubViewport (own world,
/// transparent background, a 3/4 orthographic camera framed on the model's vertices, a warm key light, a cool fill and a rim light) into a
/// small texture, cached by key in memory (least recently used dropped past memoryCap) and as PNGs in user://previews. A few are rendered
/// per frame from a queue; until one is ready, Get returns null and the caller draws the old vector icon (the asking CanvasItem is redrawn
/// when the picture arrives).
/// Keys: "it|..." an Item (ForItem), "mat:&lt;id&gt;" a pack material / block / furniture / food / potion / fish, "gem:&lt;key&gt;" a gem,
/// "pot:hp" / "pot:mp" the potions, "cube:&lt;id&gt;" a Soul Cube. Icons.Draw also takes "pv:&lt;key&gt;" and material display names.
/// Also here: the item name captions' settings (data/ui_theme.json "itemLabels") and PreviewIcon, a small control showing one picture.
/// </summary>
public partial class ItemPreview : Node
{
    // ---------------------------------------------------------------- settings
    static bool _cfg, _on = true, _disk = true; static int _px = 112, _perFrame = 2, _diskPerFrame = 8, _ver = 1, _memCap = 1200, _msaa = 4;
    static float _yaw = 35, _pitch = 24, _margin = .07f, _ambE = .65f, _refitCentre = .03f, _refitFill = .88f; static int _refits = 2; static Color _amb = new(.92f, .9f, .96f);
    static Vector3 _wTurn = new(0, -28, -45), _bTurn = new(0, -25, -35), _sTurn = new(0, -28, 0);
    static readonly List<(Vector3 dir, Color col, float e)> _lights = new();
    public static float IconScale = 1.2f, TipSize = 96, TipMatSize = 72, GlowK = .2f;
    static void Cfg()
    {
        if (_cfg) return; _cfg = true;
        _lights.Add((new Vector3(.45f, -.7f, -.55f), new Color("fff3df"), 1.25f)); _lights.Add((new Vector3(-.75f, -.15f, -.45f), new Color("d6e4ff"), .5f)); _lights.Add((new Vector3(-.25f, -.35f, 1f), Colors.White, .7f));
        if (!FileAccess.FileExists("res://data/item_preview.json")) return;
        using var doc = JsonUtil.Load("res://data/item_preview.json"); var r = doc.RootElement;
        _on = !(r.TryGetProperty("on", out var o) && o.ValueKind == JsonValueKind.False); _disk = !(r.TryGetProperty("diskCache", out var dc) && dc.ValueKind == JsonValueKind.False);
        _px = Math.Clamp((int)JsonUtil.F(r, "size", _px), 32, 512); _perFrame = Math.Clamp((int)JsonUtil.F(r, "perFrame", _perFrame), 1, 8); _diskPerFrame = Math.Clamp((int)JsonUtil.F(r, "diskLoadsPerFrame", _diskPerFrame), 1, 64);
        _ver = (int)JsonUtil.F(r, "version", _ver); _memCap = Math.Max(64, (int)JsonUtil.F(r, "memoryCap", _memCap)); _msaa = (int)JsonUtil.F(r, "msaa", _msaa);
        if (r.TryGetProperty("camera", out var c)) { _yaw = JsonUtil.F(c, "yaw", _yaw); _pitch = JsonUtil.F(c, "pitch", _pitch); _margin = JsonUtil.F(c, "margin", _margin); }
        if (r.TryGetProperty("refit", out var rf) && rf.ValueKind == JsonValueKind.Object) { _refits = Math.Clamp((int)JsonUtil.F(rf, "passes", _refits), 0, 4); _refitCentre = JsonUtil.F(rf, "centre", _refitCentre); _refitFill = JsonUtil.F(rf, "fill", _refitFill); }
        _wTurn = V(r, "weaponTurn", _wTurn); _bTurn = V(r, "bowTurn", _bTurn); _sTurn = V(r, "shieldTurn", _sTurn);
        if (r.TryGetProperty("light", out var l) && l.ValueKind == JsonValueKind.Object)
        {
            int i = 0;
            foreach (var n in new[] { "key", "fill", "rim" })
            {
                if (l.TryGetProperty(n, out var e) && e.ValueKind == JsonValueKind.Object)
                    _lights[i] = (V(e, "dir", _lights[i].dir), Col(JsonUtil.S(e, "color"), _lights[i].col), JsonUtil.F(e, "energy", _lights[i].e));
                i++;
            }
            _amb = Col(JsonUtil.S(l, "ambient"), _amb); _ambE = JsonUtil.F(l, "ambientEnergy", _ambE);
        }
        IconScale = JsonUtil.F(r, "iconScale", IconScale); TipSize = JsonUtil.F(r, "tooltipSize", TipSize); TipMatSize = JsonUtil.F(r, "tooltipMatSize", TipMatSize); GlowK = JsonUtil.F(r, "glow", GlowK);
    }
    static Vector3 V(JsonElement e, string k, Vector3 d) => e.TryGetProperty(k, out var v) && v.ValueKind == JsonValueKind.Array && v.GetArrayLength() >= 3 ? new Vector3(v[0].GetSingle(), v[1].GetSingle(), v[2].GetSingle()) : d;
    static Color Col(string s, Color d) => s != "" && Color.HtmlIsValid(s) ? Color.FromHtml(s) : d;

    static bool? _enabled;
    /// <summary>False on the online server, headless runs, or with data/item_preview.json "on": false (vector icons only).</summary>
    public static bool Enabled { get { Cfg(); return _enabled ??= _on && !Net.Dedicated && DisplayServer.GetName() != "headless"; } }

    // ---------------------------------------------------------------- item name captions (data/ui_theme.json "itemLabels")
    static bool _lbl, _lblOn = true; static float _lblMin = 44; static int _lblSize = 10, _lblMinSize = 8;
    static void LoadLabels()
    {
        if (_lbl) return; _lbl = true;
        using var doc = JsonUtil.Load("res://data/ui_theme.json");
        if (!doc.RootElement.TryGetProperty("itemLabels", out var e)) return;
        if (e.ValueKind == JsonValueKind.False) { _lblOn = false; return; }
        if (e.ValueKind != JsonValueKind.Object) return;
        _lblOn = !(e.TryGetProperty("on", out var o) && o.ValueKind == JsonValueKind.False);
        _lblMin = JsonUtil.F(e, "minCell", _lblMin); _lblSize = (int)JsonUtil.F(e, "fontSize", _lblSize); _lblMinSize = (int)JsonUtil.F(e, "minFontSize", _lblMinSize);
    }
    /// <summary>Item name captions on (ui_theme.json itemLabels.on).</summary>
    public static bool LabelsOn { get { LoadLabels(); return _lblOn; } }
    /// <summary>A cell this tall has room for its name caption (itemLabels.minCell).</summary>
    public static bool LabelFits(float h) { LoadLabels(); return _lblOn && h >= _lblMin; }
    /// <summary>The caption font size for a cell this tall.</summary>
    public static int LabelSize(float h) { LoadLabels(); return Math.Max(_lblMinSize, Math.Min(_lblSize, (int)(h * .2f))); }

    /// <summary>A name caption along the bottom of a cell: a dark band, the name shortened with an ellipsis, outlined. Returns its height.</summary>
    public static float DrawCaption(CanvasItem ci, Rect2 r, string text, Color col, int size)
    {
        var f = ThemeDB.FallbackFont; float h = size + 5;
        ci.DrawRect(new Rect2(r.Position.X + 1, r.End.Y - h, r.Size.X - 2, h - 1), new Color(0, 0, 0, .55f));
        float w = r.Size.X - 4; string t = text;
        if (f.GetStringSize(t, HorizontalAlignment.Left, -1, size).X > w)
        {
            while (t.Length > 1 && f.GetStringSize(t + "…", HorizontalAlignment.Left, -1, size).X > w) t = t[..^1];
            t = t.TrimEnd() + "…";
        }
        var at = new Vector2(r.Position.X + 2, r.End.Y - 4);
        ci.DrawStringOutline(f, at, t, HorizontalAlignment.Center, w, size, 3, new Color(0, 0, 0, .95f));
        ci.DrawString(f, at, t, HorizontalAlignment.Center, w, size, col);
        return h;
    }

    // ---------------------------------------------------------------- the cache
    static ItemPreview? _i;
    static readonly Dictionary<string, Texture2D?> _done = new();
    static readonly Dictionary<string, long> _used = new(); static long _tick;
    static readonly Dictionary<string, Func<Node3D?>> _build = new();
    static readonly List<string> _queue = new(); static readonly HashSet<string> _queued = new();
    static readonly Dictionary<string, HashSet<ulong>> _wait = new();

    /// <summary>
    /// The picture for a key, or null while it is being made (or if the thing has no picture): who (a CanvasItem drawing it) is redrawn
    /// when it is ready.
    /// </summary>
    public static Texture2D? Tex(string key, CanvasItem? who = null)
    {
        if (key == "" || !Enabled) return null;
        if (_done.TryGetValue(key, out var t)) { _used[key] = ++_tick; return t; }
        if (who != null) { if (!_wait.TryGetValue(key, out var w)) _wait[key] = w = new(); w.Add(who.GetInstanceId()); }
        if (_queued.Add(key)) _queue.Add(key);
        Ensure(); return null;
    }
    /// <summary>True when the key's picture is ready (or known to have none).</summary>
    public static bool IsDone(string key) => _done.ContainsKey(key);

    static void Ensure()
    {
        if (_i != null && IsInstanceValid(_i)) return;
        if (Engine.GetMainLoop() is not SceneTree tree) return;
        _i = new ItemPreview { Name = "ItemPreview", ProcessMode = ProcessModeEnum.Always };
        tree.Root.CallDeferred(Node.MethodName.AddChild, _i);
    }

    /// <summary>The key of an item's picture (its slot, type, model, name, rarity, element, glow, wings and forge design: all that changes its look).</summary>
    public static string ForItem(Item? it)
    {
        if (it == null) return "";
        string k = $"it|{it.Slot}|{it.Wt}|{it.Model}|{it.Name}|{it.Rar}|{it.Elem}|{it.Glow}|{(it.Wings ? 1 : 0)}|{it.WingKind}|{it.Set}|{(it.Forge == null ? "" : Hash(it.Forge, 7).ToString("x8"))}";
        if (!_build.ContainsKey(k)) { var c = it; _build[k] = () => BuildItem(c); }
        return k;
    }

    static Dictionary<string, string>? _names; static int _namesN = -1;
    /// <summary>
    /// The picture key for an Icons.Draw id: "pv:&lt;key&gt;" (explicit), "gem:&lt;key&gt;", or a pack material's display name ("Iron Ore");
    /// "" = not an item (spell and stat icons keep their vector drawing).
    /// </summary>
    public static string KeyForIcon(string id)
    {
        if (id == "" || !Enabled) return "";
        if (id.StartsWith("pv:")) return id[3..];
        if (id.StartsWith("gem:")) return GemDb.Valid(id[4..]) ? id : "";
        GatherDb.Load();
        if (_names == null || _namesN != GatherDb.Mats.Count)
        {
            _names = new(); _namesN = GatherDb.Mats.Count;
            foreach (var m in GatherDb.Mats.Values) if (m.Name != "") _names.TryAdd(m.Name, m.Id);
        }
        return _names.TryGetValue(id, out var mid) ? "mat:" + mid : "";
    }
    /// <summary>The vector icon id drawn while a key's picture is not ready.</summary>
    public static string Fallback(string key)
    {
        int c = key.IndexOf(':'); string kind = c > 0 ? key[..c] : "", id = c > 0 ? key[(c + 1)..] : "";
        return kind switch { "pot" => id == "mp" ? "mp" : "hp", "gem" => key, "mat" => GatherDb.Mat(id).Name, "cube" => "cube", "tool" => "axe", _ => "trinket" };
    }

    /// <summary>Draws a key's picture into rect (a soft glow behind it if given); while it is not ready, the vector icon fallback. True = the picture.</summary>
    public static bool Draw(CanvasItem ci, string key, string fallback, Rect2 rect, float alpha = 1f, Color? glow = null)
    {
        var c = rect.GetCenter(); float s = Mathf.Min(rect.Size.X, rect.Size.Y);
        if (glow is Color g) for (int i = 4; i >= 1; i--) ci.DrawCircle(c, s * (.18f + i * .08f), g with { A = GlowK * .35f * alpha });
        var t = Tex(key, ci);
        if (t != null) { ci.DrawTextureRect(t, new Rect2(c - new Vector2(s, s) / 2f, new Vector2(s, s)), false, new Color(1, 1, 1, alpha)); return true; }
        if (fallback != "") Icons.Draw(ci, fallback, c, s * .72f, alpha);
        return false;
    }

    static uint Hash(string s, uint seed) { uint h = 2166136261 ^ seed; foreach (char ch in s) { h ^= ch; h *= 16777619; } return h; }
    static string DiskPath(string key) => $"user://previews/{_ver}_{Hash(key, 0):x8}{Hash(key, 0x9e3779b9):x8}.png";

    static void Store(string key, Texture2D? t)
    {
        _done[key] = t; _used[key] = ++_tick;
        if (_wait.Remove(key, out var w))
            foreach (var id in w) if (InstanceFromId(id) is CanvasItem ci && IsInstanceValid(ci)) ci.QueueRedraw();
        if (_done.Count > _memCap)
            foreach (var k in _used.OrderBy(kv => kv.Value).Take(_done.Count / 4).Select(kv => kv.Key).ToList()) { _done.Remove(k); _used.Remove(k); }
    }

    // ---------------------------------------------------------------- rendering
    sealed class Worker { public SubViewport Vp = null!; public Camera3D Cam = null!; public Node3D Stage = null!; public string Key = ""; public int Wait, Pass; public bool Busy; }
    readonly List<Worker> _workers = new();
    static Basis CamBasis => Basis.FromEuler(new Vector3(Mathf.DegToRad(-_pitch), Mathf.DegToRad(_yaw), 0));
    static Basis Turn(Vector3 deg) => CamBasis * Basis.FromEuler(deg * (Mathf.Pi / 180f));

    public override void _Ready()
    {
        Cfg();
        if (_disk) DirAccess.MakeDirRecursiveAbsolute("user://previews");
        for (int k = 0; k < _perFrame; k++)
        {
            var vp = new SubViewport
            {
                Size = new Vector2I(_px, _px), TransparentBg = true, OwnWorld3D = true, RenderTargetUpdateMode = SubViewport.UpdateMode.Disabled,
                Msaa3D = _msaa >= 8 ? Viewport.Msaa.Msaa8X : _msaa >= 4 ? Viewport.Msaa.Msaa4X : _msaa >= 2 ? Viewport.Msaa.Msaa2X : Viewport.Msaa.Disabled,
                RenderTargetClearMode = SubViewport.ClearMode.Always, HandleInputLocally = false, GuiDisableInput = true,
            };
            AddChild(vp);
            var env = new Godot.Environment { BackgroundMode = Godot.Environment.BGMode.ClearColor, AmbientLightSource = Godot.Environment.AmbientSource.Color, AmbientLightColor = _amb, AmbientLightEnergy = _ambE, TonemapMode = Godot.Environment.ToneMapper.Filmic, TonemapExposure = 1.05f };
            vp.AddChild(new WorldEnvironment { Environment = env });
            var cb = CamBasis;
            foreach (var (dir, col, e) in _lights)
            {
                if (e <= 0) continue;
                var d = (cb * dir).Normalized(); var up = Mathf.Abs(d.Dot(Vector3.Up)) > .98f ? Vector3.Forward : Vector3.Up;
                vp.AddChild(new DirectionalLight3D { Basis = Basis.LookingAt(d, up), LightColor = col, LightEnergy = e, ShadowEnabled = false });
            }
            var cam = new Camera3D { Projection = Camera3D.ProjectionType.Orthogonal, Size = 1, Near = .01f, Far = 100, Current = true, Basis = cb };
            vp.AddChild(cam);
            var stage = new Node3D { Name = "Stage" }; vp.AddChild(stage);
            _workers.Add(new Worker { Vp = vp, Cam = cam, Stage = stage });
        }
    }

    public override void _Process(double delta)
    {
        int disk = 0;
        foreach (var w in _workers)
        {
            // 2026-12-05 (the owner: "all the preview of equipment are showing other equipment in the picture as well"): a refit pass leaves
            // the worker busy with its model still on the stage; starting the next key on it then drew both models into one picture (a
            // helmet with the body or a weapon in it). A busy worker takes nothing new.
            if (w.Busy) { if (++w.Wait < 2) continue; Finish(w); if (w.Busy) continue; }
            int tries = 0;
            while (_queue.Count > 0 && tries < 6)
            {
                string key = _queue[0];
                if (_done.ContainsKey(key)) { _queue.RemoveAt(0); _queued.Remove(key); continue; }
                string path = DiskPath(key);
                if (_disk && FileAccess.FileExists(path))
                {
                    if (disk >= _diskPerFrame) break;   // the rest next frame
                    _queue.RemoveAt(0); _queued.Remove(key); disk++;
                    var img = Image.LoadFromFile(path);
                    if (img != null && !img.IsEmpty()) { Store(key, ImageTexture.CreateFromImage(img)); continue; }
                }
                else { _queue.RemoveAt(0); _queued.Remove(key); }
                tries++;
                if (Start(w, key)) break;
            }
        }
    }

    bool Start(Worker w, string key)
    {
        Node3D? model = null;
        try { model = Build(key); }
        catch (Exception e) { GD.PushWarning($"[PREVIEW] {key}: {e.Message}"); }
        if (model == null) { Store(key, null); return false; }
        foreach (var old in w.Stage.GetChildren()) { w.Stage.RemoveChild(old); old.QueueFree(); }   // one model per picture, always: only this item
        w.Stage.AddChild(model);
        if (!Frame(w, model)) { w.Stage.RemoveChild(model); model.QueueFree(); Store(key, null); return false; }
        w.Key = key; w.Busy = true; w.Wait = 0; w.Pass = 0; w.Vp.RenderTargetUpdateMode = SubViewport.UpdateMode.Once;
        return true;
    }

    void Finish(Worker w)
    {
        w.Busy = false; string key = w.Key;
        Image? img = null;
        try { img = w.Vp.GetTexture().GetImage(); } catch (Exception e) { GD.PushWarning("[PREVIEW] read: " + e.Message); }
        // the picture's real bounds: skinned gear (a helmet carries the head bone's offset) or anything else off-centre / too small /
        // cut at the edge is framed again from what was drawn, and rendered once more
        if (img != null && !img.IsEmpty() && w.Pass < _refits && Refit(w, img)) { w.Pass++; w.Busy = true; w.Wait = 0; w.Vp.RenderTargetUpdateMode = SubViewport.UpdateMode.Once; return; }
        w.Key = "";
        foreach (var c in w.Stage.GetChildren()) { w.Stage.RemoveChild(c); c.QueueFree(); }
        if (img == null || img.IsEmpty() || img.GetUsedRect().Size.X <= 0) { Store(key, null); return; }
        if (img.GetFormat() != Image.Format.Rgba8) img.Convert(Image.Format.Rgba8);
        if (_disk) img.SavePng(DiskPath(key));
        Store(key, ImageTexture.CreateFromImage(img));
    }

    /// <summary>
    /// Frames the camera again from a rendered picture's used (non-transparent) rect: centres it and sizes it to the margin. False = the
    /// picture is already centred and full enough (refit.centre / refit.fill in data/item_preview.json).
    /// </summary>
    static bool Refit(Worker w, Image img)
    {
        var u = img.GetUsedRect(); int px = img.GetWidth(), py = img.GetHeight();
        if (u.Size.X <= 0 || u.Size.Y <= 0 || px <= 0) return false;
        float want = 1f / (1f + 2f * _margin);   // the share of the picture the model should fill
        bool edge = u.Position.X <= 0 || u.Position.Y <= 0 || u.End.X >= px || u.End.Y >= py;
        var c = new Vector2(u.Position.X + u.Size.X / 2f - px / 2f, u.Position.Y + u.Size.Y / 2f - py / 2f);   // pixels, y down
        float span = Mathf.Max(u.Size.X, u.Size.Y) / (float)px;
        if (!edge && c.Length() / px <= _refitCentre && span >= want * _refitFill) return false;
        float upp = w.Cam.Size / py; var b = w.Cam.Basis;
        w.Cam.Position += b.X * (c.X * upp) - b.Y * (c.Y * upp);
        w.Cam.Size *= edge ? 1.4f : Mathf.Clamp(span / want, .25f, 1.5f);
        return true;
    }

    /// <summary>
    /// A skinned mesh (chibi gear: one mesh skinned to the hero skeleton) is drawn where its bones put it, not where its raw vertices
    /// are (a helmet's head bone lifts it well above them): adds its vertices posed by the skeleton, in stage space. False = not skinned.
    /// </summary>
    static bool Skinned(MeshInstance3D mi, Node3D stage, Action<Vector3> add)
    {
        if (mi.Skin == null || mi.Skeleton.IsEmpty || mi.GetNodeOrNull(mi.Skeleton) is not Skeleton3D sk) return false;
        var skin = mi.Skin; int nb = skin.GetBindCount(); if (nb == 0) return false;
        var toStage = stage.GlobalTransform.AffineInverse() * sk.GlobalTransform;
        var bx = new Transform3D[nb];
        for (int i = 0; i < nb; i++)
        {
            int bone = skin.GetBindBone(i); if (bone < 0) bone = sk.FindBone(skin.GetBindName(i));
            bx[i] = toStage * (bone >= 0 ? sk.GetBoneGlobalPose(bone) : Transform3D.Identity) * skin.GetBindPose(i);
        }
        bool any = false;
        for (int s = 0; s < mi.Mesh.GetSurfaceCount(); s++)
        {
            var a = mi.Mesh.SurfaceGetArrays(s);
            var v = a[(int)Mesh.ArrayType.Vertex].AsVector3Array(); if (v.Length == 0 || v.Length > 60000) continue;
            var bo = a[(int)Mesh.ArrayType.Bones].AsInt32Array(); var wt = a[(int)Mesh.ArrayType.Weights].AsFloat32Array();
            int per = bo.Length / v.Length; if (per <= 0 || wt.Length < bo.Length) return false;
            for (int k = 0; k < v.Length; k++)
            {
                var p = Vector3.Zero; float tw = 0;
                for (int j = 0; j < per; j++)
                {
                    float wj = wt[k * per + j]; int b = bo[k * per + j];
                    if (wj <= 0 || b < 0 || b >= nb) continue;
                    p += (bx[b] * v[k]) * wj; tw += wj;
                }
                if (tw > 0) { add(p / tw); any = true; }
            }
        }
        return any;
    }

    /// <summary>Points the camera at the model: its vertices in camera space give the tightest square, plus the margin. False = nothing to see.</summary>
    static bool Frame(Worker w, Node3D model)
    {
        var inv = CamBasis.Inverse(); bool any = false;
        Vector3 lo = Vector3.One * 1e9f, hi = -Vector3.One * 1e9f;
        void Add(Vector3 p) { p = inv * p; lo = lo.Min(p); hi = hi.Max(p); any = true; }
        void Walk(Node n, Transform3D t)
        {
            foreach (var ch in n.GetChildren())
            {
                if (ch is not Node3D c) continue;
                if (!c.Visible) continue;
                var ct = t * c.Transform;
                if (c is MeshInstance3D mi && mi.Mesh != null && !Skinned(mi, w.Stage, Add))   // skinned gear: where the skeleton really puts it
                {
                    var faces = mi.Mesh.GetFaces();
                    if (faces.Length > 0 && faces.Length < 120000) foreach (var v in faces) Add(ct * v);
                    else { var b = mi.Mesh.GetAabb(); for (int k = 0; k < 8; k++) Add(ct * b.GetEndpoint(k)); }
                }
                Walk(c, ct);
            }
        }
        Walk(w.Stage, Transform3D.Identity);
        if (!any) return false;
        var sz = hi - lo; float span = Mathf.Max(sz.X, sz.Y);
        if (span < .0001f) return false;
        var mid = (lo + hi) / 2f;
        w.Cam.Basis = CamBasis; w.Cam.Size = span * (1f + 2f * _margin);
        w.Cam.Position = CamBasis * new Vector3(mid.X, mid.Y, hi.Z + 2f); w.Cam.Near = .01f; w.Cam.Far = sz.Z + 4f;
        return true;
    }

    // ---------------------------------------------------------------- what a key looks like
    static Node3D? Build(string key)
    {
        if (_build.TryGetValue(key, out var f)) return f();
        int c = key.IndexOf(':'); if (c <= 0) return null;
        string kind = key[..c], id = key[(c + 1)..];
        return kind switch
        {
            "mat" => BuildMat(id),
            "gem" => GemDb.Valid(id) ? Gem(GemDb.Col(id), GemDb.Tier(id)) : null,
            "pot" => Potion(id == "mp" ? new Color(.25f, .55f, 1f) : new Color(.95f, .2f, .25f)),
            "cube" => SoulCube(PetDb.Cube(id).Col),
            "tool" => Tool(id),
            _ => null,
        };
    }
    /// <summary>"tool:&lt;env model&gt;": a mining tool (data/blocks.json dig tiers "model"), turned like a weapon.</summary>
    static Node3D? Tool(string model)
    {
        var root = new Node3D(); var hold = new Node3D { Basis = Turn(_wTurn) }; root.AddChild(hold);
        if (PlacedItems.AddModel(hold, model, Vector3.Zero, 0, Vector2.Zero, 0, 1, 1f)) return root;
        root.Free(); return null;
    }

    // ---- items
    static Node3D? BuildItem(Item it)
    {
        var root = new Node3D();
        if (it.Slot == "weapon")
        {
            string wt = it.Wt ?? "sword"; var hold = new Node3D(); root.AddChild(hold); var inner = new Node3D(); hold.AddChild(inner);
            Weapons.Build(inner, wt, it);
            if (!HasMesh(inner)) { root.Free(); return null; }
            bool bow = wt == "bow";
            if (!bow) inner.RotationDegrees = new Vector3(90, 0, 0);   // built pointing -Z from the grip: blade up (+Y)
            hold.Basis = Turn(bow ? _bTurn : _wTurn);
            return root;
        }
        if (it.Slot == "shield")
        {
            var hold = new Node3D { Basis = Turn(_sTurn) }; root.AddChild(hold);
            string path = ShieldPath(it);
            if (path != "" && ResourceLoader.Exists(path) && GD.Load<PackedScene>(path)?.Instantiate() is Node3D sh) { hold.AddChild(sh); return root; }
            if (PlacedItems.AddModel(hold, "kk_adv/shield_round", Vector3.Zero, 0, Vector2.Zero, 0, 1, 1f)) return root;
            hold.AddChild(Mi(new CylinderMesh { TopRadius = .45f, BottomRadius = .45f, Height = .08f, RadialSegments = 20 }, M(Items.RarityColor(it.Rar).Lerp(new Color(.3f, .45f, .8f), .5f)), Vector3.Zero, new Vector3(90, 0, 0)));
            hold.AddChild(Mi(new SphereMesh { Radius = .12f, Height = .12f, IsHemisphere = true }, M(new Color(.9f, .75f, .35f), .3f, .7f), new Vector3(0, 0, .04f), new Vector3(90, 0, 0)));
            return root;
        }
        if (it.Slot == "cape" && it.Wings && WingPair(it) is { } wg) { root.AddChild(wg); return root; }
        if (it.Slot is "armor" or "head" or "hands" or "feet" or "cape" && GearPiece(it) is { } gp) { root.AddChild(gp); return root; }
        if (it.Slot == "trinket") return Amulet(GearFx.ColorOf(it));
        if (it.Tool != null && ToolDb.BuildModel(it) is { } tm) { var hold = new Node3D { Basis = Turn(_wTurn) }; root.AddChild(hold); tm.RotationDegrees = new Vector3(90, 0, 0); hold.AddChild(tm); return root; }   // a tool item: its tier's model and tint, the rune glow (Tools.cs)
        if (it.Slot == "pet_collar") return Collar();
        if (it.Slot == "pet_charm") { var r = Amulet(Items.RarityColor(it.Rar).Lerp(new Color(.6f, .9f, 1f), .5f)); return r; }
        root.Free();
        return PlacedItems.Look(new PlacedSave { Kind = "item", Item = it }, true, out _);
    }
    static bool HasMesh(Node n) { foreach (var c in n.GetChildren()) if (c is MeshInstance3D { Mesh: not null } || HasMesh(c)) return true; return false; }

    static JsonDocument? _avatar, _gear;
    /// <summary>The shield model an item shows in the hand (avatar.json kitShields through weapons.json kaykit.shields; the Avatar's rule).</summary>
    static string ShieldPath(Item it)
    {
        _avatar ??= JsonUtil.Load("res://data/avatar.json"); var cfg = _avatar.RootElement;
        string kit = ""; if (cfg.TryGetProperty("kitShields", out var km) && km.ValueKind == JsonValueKind.Object) foreach (var p in km.EnumerateObject()) if (p.Name == "" || it.Name.Contains(p.Name)) { kit = p.Value.GetString() ?? kit; if (p.Name != "") break; }
        string kk = KayKitWeapons.ShieldPath(it.Name, kit); if (kk != "") return kk;
        return kit != "" ? "res://assets/models/kit/weapons/" + kit + ".glb" : "";
    }

    /// <summary>The chibi gear piece the hero would wear for this item (data/kc_gear.json, the same rule as AvatarKay.GearPiece), prefix tint and all.</summary>
    static Node3D? GearPiece(Item it)
    {
        if (_gear == null) { if (!FileAccess.FileExists("res://data/kc_gear.json")) return null; _gear = JsonUtil.Load("res://data/kc_gear.json"); }
        var g = _gear.RootElement;
        if (!g.TryGetProperty("slots", out var sl) || !sl.TryGetProperty(it.Slot, out var rules) || rules.ValueKind != JsonValueKind.Array) return null;
        JsonElement? best = null;
        foreach (var r in rules.EnumerateArray())
        {
            if (r.TryGetProperty("match", out var ms) && ms.ValueKind == JsonValueKind.Array)
                foreach (var w in ms.EnumerateArray()) { string s = w.GetString() ?? ""; if (s == "" || it.Name.Contains(s, StringComparison.OrdinalIgnoreCase)) { best = r; break; } }
            if (best != null) break;
        }
        if (best is not { } b || !b.TryGetProperty("variants", out var vs) || vs.ValueKind != JsonValueKind.Array || vs.GetArrayLength() == 0) return null;
        uint h = 2166136261; foreach (char ch in it.Name) { h ^= ch; h *= 16777619; }   // AvatarKay.NameHash
        string path = JsonUtil.S(g, "folder", "res://assets/models/char/gear/") + (vs[(int)(h % (uint)vs.GetArrayLength())].GetString() ?? "");
        if (!ResourceLoader.Exists(path) || GD.Load<PackedScene>(path)?.Instantiate() is not Node3D src) return null;
        Color? tint = null;
        if (g.TryGetProperty("prefixTint", out var pt) && pt.ValueKind == JsonValueKind.Object)
            foreach (var p in pt.EnumerateObject()) if (it.Name.Contains(p.Name, StringComparison.OrdinalIgnoreCase)) { tint = Col(p.Value.GetString() ?? "", Colors.White); break; }
        if (tint is { } t)
            foreach (var n in src.FindChildren("*", "MeshInstance3D", true, false))
                if (n is MeshInstance3D mi && mi.Mesh != null)
                    for (int s = 0; s < mi.Mesh.GetSurfaceCount(); s++)
                        if (mi.GetActiveMaterial(s) is BaseMaterial3D bm) { var d = (BaseMaterial3D)bm.Duplicate(); d.AlbedoColor *= t; mi.SetSurfaceOverrideMaterial(s, d); }
        return src;
    }

    /// <summary>Golden Wings or a raid boss's wings: the chibi toy wing pair (KC_Wing.glb) spread, in its colours.</summary>
    static Node3D? WingPair(Item it)
    {
        var (feather, edge) = TwinRealms.Wings.Colors(it); var root = new Node3D();
        _avatar ??= JsonUtil.Load("res://data/avatar.json");
        string path = _avatar.RootElement.TryGetProperty("kaykit", out var kc) && kc.TryGetProperty("wings", out var kw) && kw.ValueKind == JsonValueKind.Object ? JsonUtil.S(kw, "model", "res://assets/models/char/KC_Wing.glb") : "res://assets/models/char/KC_Wing.glb";
        var fm = new StandardMaterial3D { AlbedoColor = feather.Lerp(Colors.White, .4f), Roughness = .5f, EmissionEnabled = true, Emission = feather, EmissionEnergyMultiplier = .15f };
        var em = new StandardMaterial3D { AlbedoColor = edge.Lerp(feather, .35f), Metallic = .6f, Roughness = .3f, EmissionEnabled = true, Emission = edge, EmissionEnergyMultiplier = .25f };
        var scene = ResourceLoader.Exists(path) ? GD.Load<PackedScene>(path) : null;
        foreach (float s in new[] { 1f, -1f })
        {
            var pivot = new Node3D { Position = new Vector3(s * .1f, 0, 0), Rotation = new Vector3(-.2f, s * .35f, s * .1f) }; root.AddChild(pivot);
            if (scene?.Instantiate() is Node3D wing)
            {
                wing.Scale = new Vector3(s, 1, 1); pivot.AddChild(wing);
                foreach (var n in wing.FindChildren("*", "MeshInstance3D", true, false))
                    if (n is MeshInstance3D mi && mi.Mesh != null)
                        for (int i = 0; i < mi.Mesh.GetSurfaceCount(); i++) mi.SetSurfaceOverrideMaterial(i, (mi.Mesh.SurfaceGetMaterial(i)?.ResourceName ?? "").Contains("WingEdge") ? em : fm);
            }
            else pivot.AddChild(Mi(new SphereMesh { Radius = .5f, Height = 1f }, fm, new Vector3(s * .45f, .25f, 0), null, new Vector3(1, .7f, .12f)));
        }
        return root;
    }

    // ---- materials
    static Node3D? BuildMat(string id)
    {
        GatherDb.Load(); var m = GatherDb.Mat(id);
        if (id.StartsWith(SkillRunes.Prefix)) return SkillRunes.Stone(id);   // Skill and Attack Runes: a carved rune stone tinted by its family (SkillRunes.cs)
        if (id.StartsWith(Inscriptions.Prefix)) return Inscriptions.RuneStone(id);   // inscription runes "irune_*": a slate tablet with a glowing glyph, studs for its level (Inscriptions.cs)
        // furniture and station blocks: their placed model
        if (PlacedItems.ForItem(id) is { } pd && (pd.Parts.Count > 0 || pd.Boxes.Count > 0)) return PlacedItems.Look(new PlacedSave { Kind = "pl", Pl = pd.Id }, true, out _);
        // a material's KayKit drop model (gather.json kk / dropModels): the nugget, bar, plank... that pops out in the world
        if (GatherDb.DropModel(id) is { Length: > 0 } dm) { var r = new Node3D(); if (PlacedItems.AddModel(r, dm, Vector3.Zero, 0, Vector2.Zero, 0, 1, 1f)) return r; r.Free(); }
        if (id.StartsWith("blk_") && Blocks.Exists(id[4..])) return Block(Blocks.Def(Blocks.Id(id[4..])), m.Col);
        var col = Bright(m.Col); string n = m.Name.ToLowerInvariant();
        bool Has(params string[] w) => w.Any(x => n.Contains(x) || id.Contains(x));
        if (id.StartsWith("pot_") || Has("potion", "elixir", "tonic", "draught", "brew")) return Potion(col);
        if (id.StartsWith("food_")) return Bowl(Cooking.ByFood(id)?.Col ?? col);
        if (FishDb.FishByName(m.Name) is { } fd) return Fish(Bright(fd.Col), Bright(fd.Belly));
        if (Has("lockpick")) return Lockpick();
        if (Has("mushroom", "redcap", "toadstool")) return Mushroom(col);
        if (Has("berry", "apple", "fruit", "cherry", "grape")) return Berries(col);
        if (Has("seed", "bulb", "sapling")) return Sack(col);
        if (Has("leaf", "petal", "herb", "flower", "weed", "moss", "root", "sprig", "bloom")) return Herb(col);
        if (Has("crystal", "gem", "shard", "quartz", "diamond", "ruby", "sapphire", "emerald", "amethyst", "core", "essence", "dust", "prism", "soul")) return Gem(col, 1);
        if (Has("bar", "ingot")) return Ingot(col);
        if (Has("log", "plank", "wood", "stick", "timber", "branch", "lumber")) return Log(col, Has("plank", "lumber"));
        if (Has("hide", "leather", "pelt", "cloth", "silk", "wool", "fur", "fabric", "strip", "thread", "linen")) return Cloth(col);
        if (Has("meat", "steak", "fillet", "haunch", "drumstick")) return Meat(col);
        if (Has("bone", "fang", "claw", "tooth", "horn", "skull", "tusk")) return Bone(col);
        if (Has("ore", "nugget")) return Chunk(new Color(.55f, .53f, .52f), col);
        if (Has("stone", "rock", "coal", "sand", "clay", "flint", "pebble", "scrap", "slag", "salt")) return Chunk(col, null);
        return Sack(col);
    }
    static Color Bright(Color c) { var h = Color.FromHsv(c.H, Mathf.Min(1f, c.S * 1.1f), Mathf.Clamp(c.V * 1.08f + .05f, 0, 1)); return h; }

    /// <summary>A block as a small cube in its own materials (top face separate); slabs, stairs, fences, doors and torches get their shape.</summary>
    static Node3D Block(BlockDef d, Color col)
    {
        var root = new Node3D();
        var side = Blocks.Material(d, Blocks.Face.Side) ?? M(Blocks.Tint(d)); var top = Blocks.Material(d, Blocks.Face.Top) ?? side;
        void Cube(Vector3 at, Vector3 size)
        {
            root.AddChild(Mi(new BoxMesh { Size = size }, side, at + new Vector3(0, size.Y / 2f, 0)));
            if (top != side) root.AddChild(Mi(new PlaneMesh { Size = new Vector2(size.X, size.Z) }, top, at + new Vector3(0, size.Y + .002f, 0)));
        }
        switch (d.Shape)
        {
            case "post":
                root.AddChild(Mi(new CylinderMesh { TopRadius = .06f, BottomRadius = .07f, Height = .8f, RadialSegments = 8 }, M(new Color(.5f, .34f, .2f)), new Vector3(0, .4f, 0)));
                root.AddChild(Mi(new SphereMesh { Radius = .14f, Height = .32f }, M(new Color(1f, .6f, .2f), .5f, 0, 2.5f), new Vector3(0, .9f, 0)));
                break;
            case "fence": case "gate": case "ladder":
                foreach (float x in new[] { -.4f, .4f }) Cube(new Vector3(x, 0, 0), new Vector3(.16f, 1f, .16f));
                foreach (float y in new[] { .3f, .7f }) root.AddChild(Mi(new BoxMesh { Size = new Vector3(.9f, .1f, .08f) }, side, new Vector3(0, y, 0)));
                break;
            case "door": Cube(Vector3.Zero, new Vector3(.8f, 1.6f, .14f)); break;
            case "slab": Cube(Vector3.Zero, new Vector3(1, .5f, 1)); break;
            case "stairs": Cube(Vector3.Zero, new Vector3(1, .5f, 1)); Cube(new Vector3(0, .5f, -.25f), new Vector3(1, .5f, .5f)); break;
            case "crop": return Sack(Bright(col));
            default: Cube(Vector3.Zero, Vector3.One); break;
        }
        return root;
    }

    // ---------------------------------------------------------------- simple bright meshes
    static StandardMaterial3D M(Color c, float rough = .55f, float metal = 0f, float emit = 0f) => new()
    { AlbedoColor = c, Roughness = rough, Metallic = metal, EmissionEnabled = emit > 0, Emission = c, EmissionEnergyMultiplier = emit };
    static MeshInstance3D Mi(Mesh m, Material mat, Vector3 pos, Vector3? rotDeg = null, Vector3? scale = null)
        => new() { Mesh = m, MaterialOverride = mat, Position = pos, RotationDegrees = rotDeg ?? Vector3.Zero, Scale = scale ?? Vector3.One };

    /// <summary>A primitive mesh made flat-shaded (each face its own normal, pointing away from the middle), optionally with its points moved.</summary>
    static ArrayMesh Flat(Mesh m, Func<Vector3, Vector3>? warp = null)
    {
        var a = m.SurfaceGetArrays(0); var v = a[(int)Mesh.ArrayType.Vertex].AsVector3Array(); var ix = a[(int)Mesh.ArrayType.Index].AsInt32Array();
        int n = ix.Length > 0 ? ix.Length : v.Length; Vector3 P(int i) { var p = v[ix.Length > 0 ? ix[i] : i]; return warp != null ? warp(p) : p; }
        var ctr = Vector3.Zero; foreach (var p in v) ctr += warp != null ? warp(p) : p; if (v.Length > 0) ctr /= v.Length;
        var st = new SurfaceTool(); st.Begin(Mesh.PrimitiveType.Triangles);
        for (int i = 0; i + 2 < n; i += 3)
        {
            var p0 = P(i); var p1 = P(i + 1); var p2 = P(i + 2); var nn = (p1 - p0).Cross(p2 - p0);
            if (nn.LengthSquared() < 1e-12f) continue; nn = nn.Normalized();
            if (nn.Dot((p0 + p1 + p2) / 3f - ctr) < 0) { nn = -nn; (p1, p2) = (p2, p1); }
            // Godot's front faces wind clockwise seen from outside: order the points so the outward side is the front
            var fwd = (p1 - p0).Cross(p2 - p0); if (fwd.Dot(nn) > 0) (p1, p2) = (p2, p1);
            st.SetNormal(nn); st.AddVertex(p0); st.SetNormal(nn); st.AddVertex(p1); st.SetNormal(nn); st.AddVertex(p2);
        }
        return st.Commit();
    }
    static float Jit(Vector3 p, uint seed) { uint h = Hash($"{Mathf.Round(p.X * 1000)},{Mathf.Round(p.Y * 1000)},{Mathf.Round(p.Z * 1000)}", seed); return (h % 1000) / 1000f; }

    /// <summary>A cut gem: table, crown and pavilion, more facets for higher tiers; it glows a little.</summary>
    public static Node3D Gem(Color col, int tier)
    {
        int sides = 6 + 2 * Math.Clamp(tier, 0, 4); var st = new SurfaceTool(); st.Begin(Mesh.PrimitiveType.Triangles);
        Vector3 R(float r, float y, int i, float off = 0) { float a = (i + off) * Mathf.Tau / sides; return new Vector3(Mathf.Cos(a) * r, y, Mathf.Sin(a) * r); }
        var top = new Vector3(0, .3f, 0); var bot = new Vector3(0, -.55f, 0);
        void Tri(Vector3 a, Vector3 b, Vector3 c)
        {
            var nn = (b - a).Cross(c - a).Normalized(); if (nn.Dot((a + b + c) / 3f) < 0) { nn = -nn; (b, c) = (c, b); }
            if ((b - a).Cross(c - a).Dot(nn) > 0) (b, c) = (c, b);
            st.SetNormal(nn); st.AddVertex(a); st.SetNormal(nn); st.AddVertex(b); st.SetNormal(nn); st.AddVertex(c);
        }
        for (int i = 0; i < sides; i++)
        {
            var t0 = R(.3f, .3f, i, .5f); var t1 = R(.3f, .3f, i + 1, .5f); var g0 = R(.5f, .08f, i); var g1 = R(.5f, .08f, i + 1);
            Tri(top, t0, t1); Tri(t0, g1, t1); Tri(t0, g0, g1); Tri(g0, bot, g1);
        }
        var mat = new StandardMaterial3D { AlbedoColor = col.Lerp(Colors.White, .1f), Roughness = .12f, Metallic = .25f, EmissionEnabled = true, Emission = col, EmissionEnergyMultiplier = .3f + .12f * tier, RimEnabled = true, Rim = .5f, CullMode = BaseMaterial3D.CullModeEnum.Disabled };
        var root = new Node3D(); root.AddChild(new MeshInstance3D { Mesh = st.Commit(), MaterialOverride = mat, RotationDegrees = new Vector3(18, 0, -8) });
        return root;
    }
    static Node3D Potion(Color liquid)
    {
        var r = new Node3D(); var glass = new StandardMaterial3D { AlbedoColor = new Color(.85f, .95f, 1f, .32f), Transparency = BaseMaterial3D.TransparencyEnum.Alpha, Roughness = .05f, Metallic = .1f };
        r.AddChild(Mi(new SphereMesh { Radius = .27f, Height = .54f }, M(liquid, .25f, 0, .45f), new Vector3(0, .3f, 0)));
        r.AddChild(Mi(new SphereMesh { Radius = .32f, Height = .64f }, glass, new Vector3(0, .32f, 0)));
        r.AddChild(Mi(new CylinderMesh { TopRadius = .09f, BottomRadius = .11f, Height = .22f, RadialSegments = 12 }, glass, new Vector3(0, .7f, 0)));
        r.AddChild(Mi(new CylinderMesh { TopRadius = .1f, BottomRadius = .085f, Height = .12f, RadialSegments = 10 }, M(new Color(.66f, .45f, .26f), .9f), new Vector3(0, .84f, 0)));
        r.AddChild(Mi(new SphereMesh { Radius = .06f, Height = .12f }, M(Colors.White, .1f, 0, .8f), new Vector3(-.13f, .43f, .2f)));
        return r;
    }
    static Node3D SoulCube(Color c)
    {
        var r = new Node3D();
        r.AddChild(Mi(new BoxMesh { Size = Vector3.One * .62f }, new StandardMaterial3D { AlbedoColor = c with { A = .55f }, Transparency = BaseMaterial3D.TransparencyEnum.Alpha, Roughness = .1f, EmissionEnabled = true, Emission = c, EmissionEnergyMultiplier = .4f }, Vector3.Zero, new Vector3(30, 40, 0)));
        r.AddChild(Mi(new SphereMesh { Radius = .18f, Height = .36f }, M(c.Lightened(.4f), .2f, 0, 1.5f), Vector3.Zero));
        return r;
    }
    static Node3D Amulet(Color gem)
    {
        var r = new Node3D();
        r.AddChild(Mi(new TorusMesh { InnerRadius = .32f, OuterRadius = .37f, Rings = 24, RingSegments = 8 }, M(new Color(.95f, .76f, .32f), .3f, .8f), new Vector3(0, .25f, 0), new Vector3(90, 0, 0)));
        var g = Gem(gem, 2); g.Scale = Vector3.One * .55f; g.Position = new Vector3(0, -.22f, .05f); r.AddChild(g);
        r.AddChild(Mi(new TorusMesh { InnerRadius = .12f, OuterRadius = .17f, Rings = 16, RingSegments = 6 }, M(new Color(.95f, .76f, .32f), .3f, .8f), new Vector3(0, -.1f, .02f), new Vector3(90, 0, 0)));
        return r;
    }
    static Node3D Collar()
    {
        var r = new Node3D(); var stud = M(new Color(.85f, .84f, .8f), .3f, .7f);
        r.AddChild(Mi(new TorusMesh { InnerRadius = .34f, OuterRadius = .46f, Rings = 24, RingSegments = 6 }, M(new Color(.6f, .36f, .2f), .7f), Vector3.Zero, new Vector3(70, 0, 0)));
        for (int k = 0; k < 8; k++) { float a = k * Mathf.Tau / 8; r.AddChild(Mi(new SphereMesh { Radius = .045f, Height = .09f }, stud, new Basis(Vector3.Right, Mathf.DegToRad(70)) * new Vector3(Mathf.Cos(a) * .4f, 0, Mathf.Sin(a) * .4f) + new Vector3(0, 0, 0))); }
        r.AddChild(Mi(new CylinderMesh { TopRadius = .1f, BottomRadius = .1f, Height = .03f, RadialSegments = 12 }, M(new Color(.95f, .76f, .32f), .3f, .8f), new Vector3(0, -.48f, .12f), new Vector3(90, 0, 0)));
        return r;
    }
    static Node3D Bowl(Color food)
    {
        var r = new Node3D();
        r.AddChild(Mi(new CylinderMesh { TopRadius = .46f, BottomRadius = .28f, Height = .28f, RadialSegments = 20 }, M(new Color(.62f, .42f, .26f), .8f), new Vector3(0, .14f, 0)));
        r.AddChild(Mi(new SphereMesh { Radius = .4f, Height = .4f }, M(Bright(food), .6f), new Vector3(0, .3f, 0), null, new Vector3(1, .55f, 1)));
        r.AddChild(Mi(new SphereMesh { Radius = .08f, Height = .16f }, M(new Color(.4f, .8f, .3f), .6f), new Vector3(.12f, .44f, .05f)));
        r.AddChild(Mi(new SphereMesh { Radius = .07f, Height = .14f }, M(Bright(food).Lightened(.35f), .5f), new Vector3(-.15f, .42f, -.05f)));
        return r;
    }
    static Node3D Fish(Color body, Color belly)
    {
        var r = new Node3D();
        r.AddChild(Mi(new SphereMesh { Radius = .3f, Height = .6f }, M(body, .35f, .15f), Vector3.Zero, null, new Vector3(1.8f, 1f, .55f)));
        r.AddChild(Mi(new SphereMesh { Radius = .25f, Height = .5f }, M(belly, .4f), new Vector3(.02f, -.08f, 0), null, new Vector3(1.6f, .7f, .52f)));
        r.AddChild(Mi(new CylinderMesh { TopRadius = 0, BottomRadius = .26f, Height = .3f, RadialSegments = 3 }, M(body.Darkened(.15f), .4f), new Vector3(-.62f, 0, 0), new Vector3(0, 0, -90), new Vector3(1, 1, .2f)));
        foreach (float z in new[] { -.16f, .16f }) r.AddChild(Mi(new SphereMesh { Radius = .045f, Height = .09f }, M(new Color(.05f, .05f, .08f), .1f), new Vector3(.36f, .06f, z)));
        return r;
    }
    static Node3D Herb(Color leaf)
    {
        var r = new Node3D(); var stem = M(new Color(.35f, .62f, .25f), .7f); var lm = M(leaf, .6f);
        r.AddChild(Mi(new CylinderMesh { TopRadius = .025f, BottomRadius = .035f, Height = .7f, RadialSegments = 6 }, stem, new Vector3(0, .35f, 0)));
        for (int k = 0; k < 5; k++)
        {
            float a = k * 72f, y = .25f + k * .1f;
            var p = new Node3D { Position = new Vector3(0, y, 0), RotationDegrees = new Vector3(0, a, 35) }; r.AddChild(p);
            p.AddChild(Mi(new SphereMesh { Radius = .2f, Height = .4f }, lm, new Vector3(.18f, 0, 0), null, new Vector3(1, .18f, .45f)));
        }
        r.AddChild(Mi(new SphereMesh { Radius = .1f, Height = .2f }, M(leaf.Lightened(.3f), .5f, 0, .2f), new Vector3(0, .74f, 0)));
        return r;
    }
    static Node3D Mushroom(Color cap)
    {
        var r = new Node3D();
        r.AddChild(Mi(new CylinderMesh { TopRadius = .1f, BottomRadius = .14f, Height = .45f, RadialSegments = 12 }, M(new Color(.96f, .92f, .84f), .7f), new Vector3(0, .22f, 0)));
        r.AddChild(Mi(new SphereMesh { Radius = .38f, Height = .38f, IsHemisphere = true }, M(cap, .5f), new Vector3(0, .4f, 0), null, new Vector3(1, .8f, 1)));
        foreach (var p in new[] { new Vector3(.15f, .66f, .12f), new Vector3(-.18f, .62f, .08f), new Vector3(0, .68f, -.18f), new Vector3(.26f, .55f, -.1f) })
            r.AddChild(Mi(new SphereMesh { Radius = .05f, Height = .1f }, M(Colors.White, .5f), p));
        return r;
    }
    static Node3D Berries(Color c)
    {
        var r = new Node3D(); var bm = M(c, .3f, .05f);
        foreach (var p in new[] { new Vector3(-.17f, .15f, .05f), new Vector3(.17f, .15f, .02f), new Vector3(0, .17f, -.17f), new Vector3(0, .42f, -.04f) }) r.AddChild(Mi(new SphereMesh { Radius = .17f, Height = .34f }, bm, p));
        r.AddChild(Mi(new SphereMesh { Radius = .15f, Height = .3f }, M(new Color(.35f, .7f, .28f), .6f), new Vector3(.1f, .6f, 0), new Vector3(0, 0, 30), new Vector3(1, .2f, .6f)));
        return r;
    }
    static Node3D Sack(Color c)
    {
        var r = new Node3D(); var cloth = M(new Color(.86f, .7f, .48f).Lerp(c, .3f), .9f);
        r.AddChild(Mi(new SphereMesh { Radius = .36f, Height = .72f }, cloth, new Vector3(0, .32f, 0), null, new Vector3(1, .9f, 1)));
        r.AddChild(Mi(new CylinderMesh { TopRadius = .14f, BottomRadius = .1f, Height = .16f, RadialSegments = 12 }, cloth, new Vector3(0, .68f, 0)));
        r.AddChild(Mi(new TorusMesh { InnerRadius = .08f, OuterRadius = .13f, Rings = 16, RingSegments = 6 }, M(new Color(.55f, .36f, .2f), .8f), new Vector3(0, .62f, 0)));
        r.AddChild(Mi(new SphereMesh { Radius = .1f, Height = .2f }, M(c, .5f), new Vector3(0, .78f, 0), null, new Vector3(1.3f, .7f, 1.3f)));
        return r;
    }
    static Node3D Ingot(Color c)
    {
        var r = new Node3D(); var mm = M(c.Lerp(new Color(.9f, .9f, .92f), .2f), .25f, .8f);
        foreach (var (p, y) in new[] { (new Vector3(-.2f, 0, 0), 0f), (new Vector3(.2f, 0, .05f), 0f), (new Vector3(0, .2f, .02f), 8f) })
            r.AddChild(Mi(new CylinderMesh { TopRadius = .22f, BottomRadius = .3f, Height = .2f, RadialSegments = 4 }, mm, p + new Vector3(0, .1f, 0), new Vector3(0, 45 + y, 0), new Vector3(.75f, 1, 1.6f)));
        return r;
    }
    static Node3D Log(Color c, bool plank)
    {
        var r = new Node3D(); var bark = M(c.Lerp(new Color(.5f, .34f, .2f), .5f), .9f); var cut = M(new Color(.88f, .72f, .48f), .8f);
        if (plank)
        {
            for (int k = 0; k < 3; k++) r.AddChild(Mi(new BoxMesh { Size = new Vector3(1f, .1f, .3f) }, cut, new Vector3(0, .05f + k * .11f, (k - 1) * .05f), new Vector3(0, k * 8 - 8, 0)));
            return r;
        }
        r.AddChild(Mi(new CylinderMesh { TopRadius = .22f, BottomRadius = .22f, Height = .9f, RadialSegments = 10 }, bark, new Vector3(0, .22f, 0), new Vector3(0, 0, 90)));
        foreach (float x in new[] { -.452f, .452f }) r.AddChild(Mi(new CylinderMesh { TopRadius = .19f, BottomRadius = .19f, Height = .01f, RadialSegments = 10 }, cut, new Vector3(x, .22f, 0), new Vector3(0, 0, 90)));
        return r;
    }
    static Node3D Cloth(Color c)
    {
        var r = new Node3D(); var m = M(c, .9f);
        r.AddChild(Mi(new BoxMesh { Size = new Vector3(.9f, .07f, .65f) }, m, new Vector3(0, .035f, 0), new Vector3(0, 10, 0)));
        r.AddChild(Mi(new BoxMesh { Size = new Vector3(.7f, .07f, .5f) }, M(c.Lightened(.12f), .9f), new Vector3(.05f, .11f, 0), new Vector3(0, -6, 4)));
        r.AddChild(Mi(new CylinderMesh { TopRadius = .1f, BottomRadius = .1f, Height = .55f, RadialSegments = 10 }, M(c.Darkened(.1f), .9f), new Vector3(-.3f, .2f, 0), new Vector3(90, 10, 0)));
        return r;
    }
    static Node3D Meat(Color c)
    {
        var r = new Node3D(); var bone = M(new Color(.97f, .94f, .86f), .6f);
        r.AddChild(Mi(new SphereMesh { Radius = .32f, Height = .64f }, M(c.Lerp(new Color(.85f, .35f, .32f), .5f), .6f), new Vector3(-.1f, .25f, 0), null, new Vector3(1.15f, .85f, 1)));
        r.AddChild(Mi(new CylinderMesh { TopRadius = .06f, BottomRadius = .06f, Height = .45f, RadialSegments = 8 }, bone, new Vector3(.32f, .3f, 0), new Vector3(0, 0, 60)));
        foreach (float z in new[] { -.06f, .06f }) r.AddChild(Mi(new SphereMesh { Radius = .07f, Height = .14f }, bone, new Vector3(.52f, .42f, z)));
        return r;
    }
    static Node3D Bone(Color c)
    {
        var r = new Node3D(); var bone = M(new Color(.97f, .94f, .86f).Lerp(c, .15f), .6f);
        r.AddChild(Mi(new CylinderMesh { TopRadius = .07f, BottomRadius = .07f, Height = .8f, RadialSegments = 8 }, bone, new Vector3(0, .1f, 0), new Vector3(0, 0, 75)));
        foreach (float s in new[] { -1f, 1f }) foreach (float z in new[] { -.07f, .07f }) r.AddChild(Mi(new SphereMesh { Radius = .1f, Height = .2f }, bone, new Vector3(s * .39f, .1f + s * .1f, z)));
        return r;
    }
    static Node3D Lockpick()
    {
        var r = new Node3D(); var steel = M(new Color(.82f, .85f, .9f), .3f, .8f);
        r.AddChild(Mi(new CylinderMesh { TopRadius = .025f, BottomRadius = .025f, Height = 1f, RadialSegments = 6 }, steel, Vector3.Zero, new Vector3(0, 0, 50)));
        r.AddChild(Mi(new BoxMesh { Size = new Vector3(.12f, .05f, .05f) }, steel, new Vector3(-.38f, .33f, 0), new Vector3(0, 0, 50)));
        r.AddChild(Mi(new CylinderMesh { TopRadius = .07f, BottomRadius = .07f, Height = .3f, RadialSegments = 8 }, M(new Color(.8f, .6f, .3f), .5f, .5f), new Vector3(.33f, -.28f, 0), new Vector3(0, 0, 50)));
        return r;
    }
    /// <summary>A rough rock (flat-shaded, a little lopsided), with coloured flecks for ore.</summary>
    static Node3D Chunk(Color rock, Color? fleck)
    {
        var r = new Node3D();
        var mesh = Flat(new SphereMesh { Radius = .4f, Height = .8f, RadialSegments = 7, Rings = 4 }, p => p * (.82f + .3f * Jit(p, 11)));
        var rm = M(rock, .8f); rm.CullMode = BaseMaterial3D.CullModeEnum.Disabled; r.AddChild(new MeshInstance3D { Mesh = mesh, MaterialOverride = rm, Scale = new Vector3(1.15f, .8f, 1f) });
        if (fleck is Color f)
            foreach (var p in new[] { new Vector3(.18f, .2f, .25f), new Vector3(-.22f, .12f, .27f), new Vector3(.05f, .3f, -.05f), new Vector3(.32f, -.02f, .1f), new Vector3(-.1f, .27f, .12f) })
                r.AddChild(Mi(new SphereMesh { Radius = .075f, Height = .15f, RadialSegments = 6, Rings = 3 }, M(Bright(f), .3f, .5f, .35f), p));
        return r;
    }
}

/// <summary>One item picture in a fixed square (ItemPreview); the vector icon until it is ready. Used beside names in rows and on tooltip cards.</summary>
public partial class PreviewIcon : Control
{
    public string Key = "", Fallback = ""; public Color? Glow; public float Alpha = 1f;
    public override void _Ready() { MouseFilter = MouseFilterEnum.Ignore; }
    public override void _Draw() => ItemPreview.Draw(this, Key, Fallback != "" ? Fallback : ItemPreview.Fallback(Key), new Rect2(Vector2.Zero, Size), Alpha, Glow);
    /// <summary>A square picture of this size, centred vertically in a row.</summary>
    public static PreviewIcon Make(string key, float size, string fallback = "", Color? glow = null)
        => new() { Key = key, Fallback = fallback, Glow = glow, CustomMinimumSize = new Vector2(size, size), SizeFlagsVertical = SizeFlags.ShrinkCenter, MouseFilter = MouseFilterEnum.Ignore };
}
