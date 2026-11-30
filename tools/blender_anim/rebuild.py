"""One step of the animation loop, run inside Blender (MCP bridge):
    ONLY = ["slashA"]; exec(open(r"<repo>/tools/blender_anim/rebuild.py").read())
Re-reads the engine and the swings, bakes the named ones (all when ONLY is empty), exports TR_TwoHand.glb, rewrites
attack_table.json and prints the frame checks. data/avatar.json must be given the new hit values afterwards (tools/anim_hits.ps1)."""
import bpy, io, contextlib, json, os
_R = os.path.join(os.path.expanduser("~"), "Documents", "GitHub", "twin-realms")
exec(open(os.path.join(_R, "tools", "blender_anim", "twohand.py")).read())
exec(open(os.path.join(_R, "tools", "blender_anim", "attacks.py")).read())
_only = globals().get("ONLY") or None
with contextlib.redirect_stdout(io.StringIO()):
    _rep = build_attacks(only=_only)
    _names = export(os.path.join(_R, "assets", "models", "anim", "TR_TwoHand.glb"))
json.dump({k: [v[0], round(v[3], 3), round(v[1], 2)] for k, v in ATTACKS.items()},
          open(os.path.join(_R, "tools", "blender_anim", "attack_table.json"), "w"), indent=1)
for _k, _r in _rep.items():
    _legs = [p for p in _r["problems"] if " leg " in p]; _other = [p for p in _r["problems"] if " leg " not in p]
    _worst = max((float(p.rsplit(" ", 1)[1]) for p in _legs), default=0)
    if _legs: print("   legs:", _legs[0].split(" ", 1)[1], "...", _legs[-1].split(" ", 1)[1], f"({len(_legs)} frames)")
    print(f"{_k}: {ATTACKS[_k][1]:.2f}s hit {ATTACKS[_k][3]:.3f} (f{_r['hit_frame']}/{_r['frames']}) blade peak {_r['peak']}@f{_r['peak_frame']} "
          f"outside {_r['fastest_outside_strike']} jerk {_r['jerk_outside_strike']} hand {_r['hand_turn']}@f{_r['hand_turn_frame']} leg short {_worst:.3f} blade-through-shield frames {_r['shield_frames']} other {_other[:3]}")
print("exported", len(_names), "clips")
bpy.ops.wm.save_mainfile()
