using Godot;

namespace TwinRealms;

/// <summary>
/// The pet frame (A-20): on the right, just above the minimap (nothing else is drawn there). The active pet's portrait badge, name and
/// level, its health bar, a stamina bar while you ride it (or the horse), "IN ITS CUBE 42 s" while it is knocked out, its order
/// (follow / stay), and a note when it has pet points to spend. During a Soul Merge: the merge pool as its health and the time left
/// as a second bar; afterwards a thin bar while the merge recharges. Hidden with no active pet and no mount (pets.json rules.hudPet 0 = off).
/// </summary>
public partial class HudCanvas
{
    float _petTxtT; object? _petFor; string _petName = "", _petSub = "", _petLetter = "?", _petLv = "";
    void DrawPet(Player p, Vector2 sz, float u, float pad, int f)
    {
        if (PetDb.R("hudPet", 1) <= 0 || Arenas.Active) return;
        var a = PetWorld.Active; bool horse = p.Mounted && !p.MountIsPet;
        if (a == null && !horse) return;
        float w = Mathf.Max(200, u * 15), h = f * 2.2f + 26, x = sz.X - pad - w, y = sz.Y - pad - u * 14 - 14 - h;
        Glass(new Rect2(x, y, w, h), false);
        float br = h * .36f; var bc = new Vector2(x + 10 + br, y + h / 2);
        string name, sub; Color col; float hp = 1; bool ko = false;
        // the texts (name, its letter, the order line, the level) are composed 4 times a second, not every frame (round 24: HUD garbage)
        _petTxtT -= (float)GetProcessDeltaTime(); bool fresh = _petTxtT <= 0 || !ReferenceEquals(a, _petFor); if (fresh) { _petTxtT = .25f; _petFor = a; }
        if (a != null)
        {
            var sp = a.Sp(); col = PetDb.RarityColor(sp.Rarity); ko = a.Ko();
            var o = PetWorld.Out; hp = ko ? 0 : o != null && IsInstanceValid(o) && o.S == a && o.MaxHp > 0 ? Mathf.Clamp(o.Hp / o.MaxHp, 0, 1) : Mathf.Clamp(a.HpFrac, 0, 1);
            bool merged = p.Form?.Pet == a;
            if (merged) { hp = Mathf.Clamp(p.MergeHp / Mathf.Max(1f, p.MergeHpMax), 0, 1); col = col.Lerp(p.Form!.Col, .5f); }   // Soul Merge: the pool that takes the blows
            if (fresh)
            {
                int free = PetTree.Free(a); _petName = a.Name(); _petLv = $"Lv {a.Level}";
                _petSub = ko ? $"IN ITS CUBE  {Mathf.CeilToInt(a.KoT)} s" : merged ? $"SOUL MERGE  {Mathf.CeilToInt(p.FormLeft)} s  ·  {Inputs.KeyOf(Inputs.PetMerge)} part"
                    : PetWorld.Riding ? $"RIDING  ·  {Inputs.KeyOf(Inputs.PetStay)} attack" : free > 0 ? $"{free} pet point{(free == 1 ? "" : "s")}  ({Inputs.KeyOf(Inputs.PetsUi)})" : a.Stay ? "STAY" : a.Aggro.ToUpper();
                if (!ko && !merged && SoulMerge.CdLeft > 0) _petSub += $"  ·  merge {Mathf.CeilToInt(SoulMerge.CdLeft)} s";
                _petLetter = _petName.Length > 0 ? _petName[..1].ToUpper() : "?";
            }
            name = _petName; sub = _petSub;
        }
        else { col = new Color(.75f, .6f, .4f); string ms = p.MountSpecies; name = ms != "" && ms != "horse" ? PetDb.Species(ms).Name : "Horse"; sub = "RIDING"; if (fresh) _petLetter = name.Length > 0 ? name[..1] : "H"; }   // (a /ride creature: its name)
        DrawCircle(bc, br, new Color(.06f, .05f, .045f)); DrawCircle(bc, br - 3, col.Darkened(.45f)); DrawArc(bc, br - 1, 0, Mathf.Tau, 24, ko ? UiTheme.Dim : col, 2f, true);
        string letter = _petLetter; int lf = (int)(br * 1.1f); var ls = F.GetStringSize(letter, HorizontalAlignment.Left, -1, lf);
        DrawString(F, bc + new Vector2(-ls.X / 2, ls.Y * .32f), letter, HorizontalAlignment.Left, -1, lf, new Color(.95f, .9f, .8f, ko ? .5f : 1f));
        float tx = bc.X + br + 10, tw = x + w - 10 - tx;
        Txt(new Vector2(tx, y + f + 5), name, f, ko ? UiTheme.Dim : Parch, HorizontalAlignment.Left, tw);
        if (a != null) Txt(new Vector2(tx, y + f + 5), _petLv, Mathf.Max(10, f - 2), UiTheme.Accent, HorizontalAlignment.Right, tw);
        float by = y + f + 11;
        if (a != null) { SlantBar(new Rect2(tx, by, tw, 7), hp, hp > .5f ? new Color("5be37d") : hp > .25f ? new Color("f2d14b") : new Color("c0281f"), 4, 0); by += 10; }
        if (a != null && p.Form?.Pet == a) { SlantBar(new Rect2(tx, by, tw * .8f, 5), Mathf.Clamp(p.FormLeft / Mathf.Max(1f, p.FormTime), 0, 1), p.Form.Col, 3, 0); by += 8; }   // the merge meter: time left
        else if (a != null && SoulMerge.CdLeft > 0 && !ko) { SlantBar(new Rect2(tx, by, tw * .8f, 3), 1 - SoulMerge.CdLeft / Mathf.Max(1f, SoulMerge.CdMax), new Color(.4f, .55f, .5f), 2, 0); by += 6; }   // recharging
        if (p.Mounted && p.MountStMax > 0) { SlantBar(new Rect2(tx, by, tw * (a != null ? .8f : 1f), 5), p.MountSt / p.MountStMax, p.MountFlies ? new Color("6aa8e8") : new Color("b8a04a"), 3, 0); by += 8; }
        Txt(new Vector2(tx, y + h - 5), sub, Mathf.Max(10, f - 3), ko ? new Color(1f, .6f, .5f) : UiTheme.Dim, HorizontalAlignment.Left, tw);
    }
}
