using Godot;

namespace TwinRealms;

/// <summary>The corgi in the Pets window (2026-12-06, CorgiWorld.cs): the companion's card (happiness, the corgi form, release with a confirm) and the Navi Chow note.</summary>
public partial class Ui
{
    void CorgiSection(VBoxContainer lv)
    {
        var s = CorgiWorld.Save;
        if (s.Chow) Row(lv, "Navi Chow: corgis remember your taste. Taming gains are much lower until a Corgi Shrine cleanses it (half your gold and a level).", new Color(.95f, .6f, .35f), 13);
        if (!s.Owned) return;
        Header("Corgi", lv);
        var pl = Player.Instance; bool form = pl?.CorgiForm == true; string? why = pl == null ? "No hero" : form ? null : pl.CorgiFormWhy();
        AddRow(lv, $"{s.Name}, happiness {s.Happy:0}/100. Follows you, never fights, brings drops and gold to you and digs up little finds. Pet it and feed it bones. It can never be traded, sold, dropped or stored." + (why != null ? $"\n{why}" : ""),
            Parch, form ? "Change back" : "Corgi form", () => { Close(); Player.Instance?.CorgiFormToggle(); }, why == null);
        AddRow(lv, $"Corgi form: no time limit or cost. Fly freely ({Inputs.KeyOf(Inputs.Jump)} held to rise, {Inputs.KeyOf(Inputs.Roll)} to dive) and build quickly with your own blocks; no fighting. If its health runs out, you fall and the corgi runs back to the wild. Key {Inputs.KeyOf(Inputs.ShapeLast)} changes back.",
            Dim, _petConfirm == "corgi" ? "Really release?" : "Release", () =>
            {
                if (_petConfirm != "corgi") { _petConfirm = "corgi"; OpenPets(null); return; }
                _petConfirm = ""; CorgiWorld.Release(); OpenPets(null);
            });
    }
}
