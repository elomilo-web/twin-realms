using Godot;

namespace TwinRealms;

/// <summary>
/// Lock-on targeting. Tab (or middle mouse) locks the enemy nearest the screen centre; Tab or middle mouse again cycles to the next one, Q releases.
/// While locked the camera turns to keep the target in view, attacks and spells aim at it, and a ring marks it on the ground.
/// Auto target (Settings > Game): with nothing locked, attacks and spells aim at a soft target picked by the chosen rule
/// (monsters that hit you or that you hit, the nearest, or the one with the least health). The camera stays free; a thinner ring marks it.
/// </summary>
public static class Targeting
{
    public static Enemy? Current { get; private set; }
    /// <summary>The auto target (only while nothing is locked).</summary>
    public static Enemy? Soft { get; private set; }
    /// <summary>What attacks and spells aim at: the lock, else the auto target.</summary>
    public static Enemy? Aim => Current ?? Soft;
    /// <summary>2026-12-06 (the owner: "targeting is too aggressive and is targeting monsters very far away"): Tab lock reaches game.target.lockRange m (was 32), the auto / soft target game.target.softRange m (was 22); a lock is dropped past lockRange x dropMul.</summary>
    public static float MaxRange => Tune.F("target.lockRange", 18f);
    public static float AutoRange => Tune.F("target.softRange", 8f);
    public static readonly string[] AutoModes = { "Off", "Monsters that hit you", "Nearest", "Lowest health" };
    static MeshInstance3D? _ring; static StandardMaterial3D? _ringMat;
    static Enemy? _hostile; static float _hostileT, _pickT;

    public static void Toggle(bool cycle)
    {
        var p = Player.Instance; if (p == null) return;
        var next = Pick(p, cycle ? Current : null);
        if (next == null) { if (!cycle) Clear(); return; }
        Set(next);
    }
    public static void Clear() { Current = null; if (_ring != null && GodotObject.IsInstanceValid(_ring)) _ring.Visible = false; if (_ret != null && GodotObject.IsInstanceValid(_ret)) _ret.Visible = false; }
    static Label3D? _ret; static float _lostT;

    /// <summary>Nearest valid enemy within range (optionally only on one screen side: -1 left, +1 right).</summary>
    static Enemy? Nearest(Player p, float range, Enemy? skip, int side)
    {
        var cam = p.Rig?.Camera; if (cam == null) return null;
        var inv = cam.GlobalTransform.AffineInverse(); Enemy? best = null; float bs = 1e9f;
        foreach (var n in Enemy.All)
        {
            if (n is not Enemy e || e == skip || !Valid(e, p, range) || e.Proxy) continue;
            if (side != 0) { var l = inv * (e.GlobalPosition + Vector3.Up); if (l.Z > 0 || l.X * side <= 0) continue; }
            float d = (e.GlobalPosition - p.GlobalPosition).Length(); if (d < bs) { bs = d; best = e; }
        }
        return best;
    }

    /// <summary>Lock switch by flicking: nearest enemy within 25 m on the given screen side (-1 left, +1 right).</summary>
    public static bool SwitchSide(int dir)
    {
        var p = Player.Instance; if (p == null || Current == null) return false;
        var nx = Nearest(p, MaxRange, Current, dir); if (nx == null || !Sighted(p, nx)) return false;
        Set(nx); return true;
    }

    static PhysicsRayQueryParameters3D? _sq; static Rid _sqFor; static readonly Variant KCol = "collider";
    /// <summary>A clear line from the hero's eyes to the foe's chest: no full block between (Hitbox.BlockClear) and no wall (one reused ray).</summary>
    static bool Sighted(Player p, Enemy e)
    {
        var from = p.GlobalPosition + Vector3.Up * 1.6f; var to = e.GlobalPosition + Vector3.Up * Mathf.Max(.6f, e.HeightM() * .6f);
        if (!Hitbox.BlockClear(from, to, .2f, Mathf.Max(.3f, e.Def.R * e.ScaleF()))) return false;
        var q = _sq ??= new PhysicsRayQueryParameters3D();
        q.From = from; q.To = to; q.CollisionMask = 1; q.CollideWithBodies = true; q.CollideWithAreas = false;
        if (_sqFor != p.GetRid()) { _sqFor = p.GetRid(); q.Exclude = new Godot.Collections.Array<Rid> { _sqFor }; }
        using var r = p.GetWorld3D().DirectSpaceState.IntersectRay(q);
        return r.Count == 0 || r[KCol].As<Node>() is Enemy;
    }

    /// <summary>Small gold diamond billboard at the locked target's chest, pulsing gently.</summary>
    static void Reticle(Enemy? e)
    {
        if (_ret == null || !GodotObject.IsInstanceValid(_ret))
        {
            _ret = new Label3D { Text = "◆", Billboard = BaseMaterial3D.BillboardModeEnum.Enabled, NoDepthTest = true, Shaded = false, FontSize = 64, PixelSize = .006f, OutlineSize = 6, OutlineModulate = new Color(.12f, .08f, .02f, .9f), Modulate = new Color(.95f, .78f, .32f), RenderPriority = 10, OutlineRenderPriority = 9 };
            Game.Root?.AddChild(_ret);
        }
        _ret.Visible = e != null; if (e == null) return;
        float pu = .5f + .5f * Mathf.Sin(Time.GetTicksMsec() * .006f);
        _ret.GlobalPosition = e.GlobalPosition + Vector3.Up * Mathf.Max(.6f, e.HeightM() * .6f);
        _ret.Scale = Vector3.One * (.9f + .2f * pu);
        _ret.Modulate = new Color(.95f, .78f, .32f, .7f + .3f * pu);
    }
    public static void Set(Enemy e)
    {
        Current = e; Soft = null; _lostT = 0; Sfx.Play("click");
        Ring(); _ring!.Visible = true;
    }
    static void Ring()
    {
        if (_ring != null && GodotObject.IsInstanceValid(_ring)) return;
        _ringMat = new StandardMaterial3D { AlbedoColor = new Color(1f, .35f, .25f, .85f), ShadingMode = BaseMaterial3D.ShadingModeEnum.Unshaded, Transparency = BaseMaterial3D.TransparencyEnum.Alpha, NoDepthTest = true };
        _ring = new MeshInstance3D { Mesh = new TorusMesh { InnerRadius = .9f, OuterRadius = 1f, Rings = 40, RingSegments = 3 }, CastShadow = GeometryInstance3D.ShadowCastingSetting.Off, MaterialOverride = _ringMat };
        Game.Root?.AddChild(_ring);
    }

    /// <summary>A monster hit us or we hit it (auto target "monsters that hit you" follows the latest one).</summary>
    public static void NoteHostile(Enemy e) { _hostile = e; _hostileT = World.Clock; if (Game.Set.AutoTarget == 1 && Current == null) _pickT = 0; }

    static bool Valid(Enemy? e, Player p, float range) => e != null && GodotObject.IsInstanceValid(e) && !e.Dead && e.Active && e.Visible && !e.Def.Flee && (e.GlobalPosition - p.GlobalPosition).Length() <= range;

    /// <summary>
    /// Where a point sits on screen, seen from the crosshair: false when it is behind the camera or outside the visible picture (with a small
    /// margin); ang = radians between the crosshair ray and the point. Uses the camera's real view (GetCameraTransform includes the
    /// over-the-shoulder HOffset/VOffset, so the axis passes through the reticle at the screen centre) and the real frustum: vertical FOV from
    /// Camera3D.Fov (keep-height) and horizontal from the viewport's aspect, so wide screens reach further sideways than up and down.
    /// Before 2026-12-05 targeting measured from the un-offset camera position and accepted a 63-degree cone in every direction, which picked
    /// foes above or below the screen edge and leaned the "centre" away from the crosshair.
    /// </summary>
    public static bool OnScreen(Camera3D cam, Vector3 at, out float ang, float margin = .97f)
    {
        ang = Mathf.Pi;
        var local = cam.GetCameraTransform().AffineInverse() * at; if (local.Z > -.05f) return false;   // behind (or on) the lens
        float depth = -local.Z, tx = local.X / depth, ty = local.Y / depth;
        var size = cam.GetViewport()?.GetVisibleRect().Size ?? new Vector2(16, 9); float aspect = size.Y > 0 ? size.X / size.Y : 1.78f;
        float tanV = Mathf.Tan(Mathf.DegToRad(cam.Fov) * .5f), tanH = tanV * aspect;
        if (cam.KeepAspect == Camera3D.KeepAspectEnum.Width) { tanH = tanV; tanV = tanH / aspect; }
        ang = Mathf.Atan(Mathf.Sqrt(tx * tx + ty * ty));
        return Mathf.Abs(tx) <= tanH * margin && Mathf.Abs(ty) <= tanV * margin;
    }

    /// <summary>Best candidate: alive, active, in range, in front of the camera; scored by angle from screen centre and distance. Skips "after" when cycling.</summary>
    static Enemy? Pick(Player p, Enemy? after)
    {
        var cam = p.Rig?.Camera; if (cam == null) return null;
        Enemy? best = null; float bs = 1e9f; Enemy? first = null; float fs = 1e9f;
        foreach (var n in Enemy.All)
        {
            if (n is not Enemy e || e.Dead || !e.Active || !e.Visible || e.Def.Flee) continue;
            float dist = (e.GlobalPosition - p.GlobalPosition).Length();
            if (dist > MaxRange || !OnScreen(cam, e.GlobalPosition + Vector3.Up, out float ang) || !Sighted(p, e)) continue;
            float score = ang * 12f + dist * .25f;
            if (score < fs) { fs = score; first = e; }
            if (e == after) continue;
            if (after != null) { OnScreen(cam, after.GlobalPosition + Vector3.Up, out float aa); float as_ = aa * 12f + (after.GlobalPosition - p.GlobalPosition).Length() * .25f; if (score <= as_) continue; }
            if (score < bs) { bs = score; best = e; }
        }
        return best ?? (after != null ? first : null);
    }

    /// <summary>The auto target by the chosen rule (Settings > Game > Auto target).</summary>
    static Enemy? PickAuto(Player p, int mode)
    {
        if (Inputs.UsingPad && p.Rig?.Camera is { } cam)
        {
            // pad aim assist: the foe nearest the screen centre within ~12 degrees wins
            Enemy? ab = null; float aa = Mathf.DegToRad(12f);
            foreach (var n in Enemy.All)
            {
                if (n is not Enemy e || !Valid(e, p, AutoRange) || e.Proxy) continue;
                if (OnScreen(cam, e.GlobalPosition + Vector3.Up, out float ang) && ang < aa && Sighted(p, e)) { aa = ang; ab = e; }
            }
            if (ab != null) return ab;
        }
        if (mode == 1)
        {
            // the monster that last hit us or that we last hit, while the fight is fresh; otherwise the nearest one that is chasing us
            if (Valid(_hostile, p, AutoRange) && World.Clock - _hostileT < 8f && Sighted(p, _hostile!)) return _hostile;
        }
        Enemy? best = null; float bs = 1e9f; var cam0 = p.Rig?.Camera;
        foreach (var n in Enemy.All)
        {
            if (n is not Enemy e || !Valid(e, p, AutoRange) || e.Proxy) continue;
            float dist = (e.GlobalPosition - p.GlobalPosition).Length();
            // in front of the camera first: one off screen counts only when very close (target.softBehind m), and the angle from the
            // crosshair weighs in (target.softAngleW m per radian), so the foe you look at wins over a nearer one beside you
            float ang = 0f; bool seen = cam0 == null || OnScreen(cam0, e.GlobalPosition + Vector3.Up, out ang);
            if (!seen && dist > Tune.F("target.softBehind", 2.5f)) continue;
            if (!Sighted(p, e)) continue;
            float score = (mode == 3 ? e.Hp + dist * .01f : dist) + (seen ? ang : Mathf.Pi) * Tune.F("target.softAngleW", 4f);
            if (score < bs) { bs = score; best = e; }
        }
        // "hit you" mode with nothing fresh: only the closest foe within a few steps (so it never pulls you toward idle camps)
        if (mode == 1 && best != null && (best.GlobalPosition - p.GlobalPosition).Length() > 8f) return null;
        return best;
    }

    /// <summary>Called every frame by the player: drops dead or far targets, picks the auto target and moves the ring.</summary>
    public static void Tick(Player p)
    {
        if (Current != null)
        {
            bool gone = !GodotObject.IsInstanceValid(Current) || Current.Dead || !Current.Active;
            if (!gone)
            {
                // lost: beyond 30 m or no line of sight for 1.5 s
                float far = (Current.GlobalPosition - p.GlobalPosition).Length();
                bool lost = !Sighted(p, Current);
                _lostT = lost ? _lostT + (float)p.GetPhysicsProcessDeltaTime() : 0f;
                gone = _lostT > Tune.F("target.lostSight", 1.2f) || far > MaxRange * Tune.F("target.dropMul", 1.25f);   // beyond range: dropped at once
            }
            if (gone)
            {
                var old = Current; Clear();
                if (old != null && GodotObject.IsInstanceValid(old) && old.Dead && Game.Set.AutoTarget > 0) { var nx = Nearest(p, Mathf.Min(12f, MaxRange), old, 0); if (nx != null && Sighted(p, nx)) Set(nx); }
            }
        }
        int mode = Game.Set.AutoTarget;
        if (Current != null || mode <= 0) Soft = null;
        else
        {
            if (Soft != null && (!Valid(Soft, p, AutoRange * 1.25f) || !Sighted(p, Soft))) { Soft = null; _pickT = 0; }
            _pickT -= (float)p.GetPhysicsProcessDeltaTime();
            if (_pickT <= 0) { _pickT = mode == 3 ? .25f : .4f; Soft = PickAuto(p, mode); }
        }
        var t = Aim;
        if (t == null) { if (_ring != null && GodotObject.IsInstanceValid(_ring)) _ring.Visible = false; if (_ret != null && GodotObject.IsInstanceValid(_ret)) _ret.Visible = false; return; }
        Ring(); _ring!.Visible = true;
        _ringMat!.AlbedoColor = Current != null ? new Color(.9f, .72f, .3f, .8f) : new Color(1f, .8f, .35f, .5f);   // locked: gothic gold; auto: soft gold
        Reticle(Current);
        float r = t.Def.R * t.ScaleF() * 1.6f + .4f; _ring.GlobalPosition = t.GlobalPosition + Vector3.Up * .08f; _ring.Scale = new Vector3(r, Current != null ? .4f : .25f, r); _ring.RotateY(.02f);
    }
}
