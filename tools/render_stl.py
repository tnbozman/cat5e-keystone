"""render_stl.py - build print-ready STLs from the feature list the C# preview writes.

    dotnet run --project preview -- out --preview      # writes out/features.json
    python tools/render_stl.py out/features.json out   # writes out/*.stl and out/*.png

Needs: pip install manifold3d numpy  (and OpenSCAD on the PATH for the preview images)

This is the second renderer for the same features SOLIDWORKS draws (SwBuilder.cs): every slab is an XY
polygon extruded symmetrically by `width` about Z = zc, applied in order. Use it to print without
SOLIDWORKS, or to check that a SOLIDWORKS run matches (compare the volumes both print).
"""
import json
import sys
from pathlib import Path

import numpy as np
from manifold3d import CrossSection, Manifold, Mesh


def build(part):
    solid = None
    for f in part["features"]:
        pts = f["pts"]
        if CrossSection([pts]).area() < 0:  # make it counter-clockwise
            pts = pts[::-1]
        slab = CrossSection([pts]).extrude(f["width"]).translate([0, 0, f["zc"] - f["width"] / 2])
        if f["cut"]:
            solid = solid - slab
        else:
            solid = slab if solid is None else solid + slab
    return solid


def write_stl(m, path):
    mesh = m.to_mesh()
    v = np.asarray(mesh.vert_properties)[:, :3]
    t = np.asarray(mesh.tri_verts)
    tri = v[t]
    n = np.cross(tri[:, 1] - tri[:, 0], tri[:, 2] - tri[:, 0])
    n /= np.linalg.norm(n, axis=1, keepdims=True) + 1e-12
    with open(path, "wb") as fh:
        fh.write(b"keystone".ljust(80, b" "))
        fh.write(np.uint32(len(t)).tobytes())
        rec = np.zeros(len(t), dtype=[("n", "<f4", 3), ("v", "<f4", (3, 3)), ("a", "<u2")])
        rec["n"], rec["v"] = n, tri
        fh.write(rec.tobytes())


def on_bed(m):
    lo = np.asarray(m.bounding_box()[:3])
    return m.translate(list(-lo))


def render_png(out, wires, path, view, parts=("body", "lid"), section=None, wires_on=True):
    """Preview image via OpenSCAD (optional: skipped if openscad isn't installed).
    view = OpenSCAD --camera (translate x,y,z, rotate x,y,z, distance). section = keep Z below this."""
    import shutil, subprocess
    if not shutil.which("openscad"):
        return
    col = {"body": "[0.92,0.92,0.9]", "lid": "[0.45,0.65,0.9]", "section": "[0.92,0.92,0.9]"}
    # model Y up -> OpenSCAD Z up; the section is viewed straight down onto its cut face instead
    s = ["$fn=12;", "rotate([90,0,0]) {" if section is None else "{"]
    for p in parts:
        s.append(f'color({col[p]}) import("{(out / ("_model_" + p + ".stl")).resolve()}");')
    if wires_on and wires is not None:
        for z, c in zip(wires["pins_z"], WIRE_COLOURS):
            if section is not None and z > section + 0.3:
                continue
            pts = wire_path(wires, z)
            r = wires["d"] / 2
            for a, b in zip(pts[:-1], pts[1:]):
                s.append(f'color("{c}") hull(){{ translate({list(a)}) sphere(r={r}); translate({list(b)}) sphere(r={r}); }}')
    s.append("}")
    scad = path.with_suffix(".scad")
    scad.write_text("\n".join(s))
    cmd = ["openscad", "-o", str(path), "--imgsize=1200,900", "--colorscheme=Tomorrow", "--projection=p",
           "--viewall", "--autocenter", "--camera=0,0,0," + ",".join(str(v) for v in view) + ",100", str(scad)]
    if shutil.which("xvfb-run"):  # headless Linux
        cmd = ["xvfb-run", "-a"] + cmd
    subprocess.run(cmd, check=True, capture_output=True)
    scad.unlink()


def section_png(body, lid, w, path):
    """2D section through pin 4 (Z = +0.51): where the wire runs and what the tongue does."""
    import matplotlib
    matplotlib.use("Agg")
    import matplotlib.pyplot as plt
    z = w["pins_z"][3]
    fig, ax = plt.subplots(figsize=(10, 6.5), dpi=130)
    for m, colour in ((body, "#d9d9d6"), (lid, "#8fb4e6")):
        for poly in m.slice(z).to_polygons():
            p = np.asarray(poly)
            ax.fill(p[:, 0], p[:, 1], color=colour, ec="#555", lw=0.6)
    p = wire_path(w, z)
    ax.plot(p[:, 0], p[:, 1], color=WIRE_COLOURS[3], lw=2.5, solid_capstyle="round", label="pin 4 conductor (blue)")
    # (point, label position, text)
    notes = [((w["drop_x"], w["root_top"]), (-1.5, 7.5), "comb: wire turns up,\nstays below the floor"),
             ((w["tongue_x0"] + 3, w["root_top"] - 0.25), (4.5, -3.2), "spring tongue (flexes down)"),
             ((w["peak_x"], w["tip_top"] + w["d"]), (8.5, 10.0), "contact point"),
             ((w["set_x"], w["tip_top"] - 0.6), (17.5, 9.5), "setting hole: wire tip\npushed in 1.3 mm"),
             ((18, w["groove_y"]), (18, -3.2), "compensation slot: insulated wires,\npairs reversed, closed by the lid"),
             ((28, 2.5), (26.5, 6.0), "cable jacket + tie"),
             ((6, 17.3), (6, 22.5), "latch arm and catch")]
    for xy, txt_xy, t in notes:
        ax.annotate(t, xy, xytext=txt_xy, fontsize=8.5, arrowprops=dict(arrowstyle="->", lw=0.7, color="#333"))
    ax.text(7, 7.5, "RJ45 opening", fontsize=9, color="#555")
    ax.set_xlim(-3, 37)
    ax.set_ylim(-4.5, 24)
    ax.set_aspect("equal")
    ax.set_xlabel("depth from the front face (mm)")
    ax.set_ylabel("height (mm)")
    ax.set_title("Section through pin 4. Front of the jack on the left, cable enters on the right", fontsize=10)
    ax.legend(loc="upper right", fontsize=8)
    ax.grid(alpha=0.25)
    fig.tight_layout()
    fig.savefig(path)
    plt.close(fig)


WIRE_COLOURS = ["#f0a040", "#e07000", "#60c060", "#2050d0", "#7090ff", "#108010", "#b08060", "#6b3e1e"]


def wire_path(w, z):
    # the conductor's centre line: out of the cradle, along its groove, up the comb, over the tongue, into the tip notch
    gy, dx, r = w["groove_y"], w["drop_x"], w["d"] / 2
    rt, top, rx, px = w["root_top"], w["tip_top"], w["ramp_x"], w["peak_x"]
    pts = [
        (w["body_l"] + 9, 2.8), (w["body_l"] + 1, gy), (dx, gy), (dx, rt + r),
        (rx, rt + r), (px, top + r), (w["set_x"], top + r - 0.1), (w["set_x"], top - w["set_depth"] + r),
    ]
    return np.array([(x, y, z) for x, y in pts])


def main():
    src = Path(sys.argv[1] if len(sys.argv) > 1 else "out/features.json")
    out = Path(sys.argv[2] if len(sys.argv) > 2 else src.parent)
    out.mkdir(parents=True, exist_ok=True)
    d = json.loads(src.read_text())
    parts = {p["name"]: build(p) for p in d["parts"]}
    for name, m in parts.items():
        lo, hi = np.asarray(m.bounding_box()[:3]), np.asarray(m.bounding_box()[3:])
        print(f"{name}: volume {m.volume() / 1000:.3f} cm3, {m.num_tri()} triangles, genus {m.genus()}, "
              f"bounds {np.round(lo, 2)} .. {np.round(hi, 2)}, pieces {len(m.decompose())}")
    # Print orientation. Body: on its side, the -Z face on the bed (the spring tongue starts on that face).
    write_stl(on_bed(parts["KEYSTONE_BODY"]), out / "keystone_body.stl")
    # Lid: flat, the face that meets the body on the bed (model Y -> -Z).
    lid = parts["KEYSTONE_LID"].rotate([-90, 0, 0])
    write_stl(on_bed(lid), out / "keystone_lid.stl")
    print("Wrote", out / "keystone_body.stl", "and", out / "keystone_lid.stl")

    w = d.get("wires")
    write_stl(parts["KEYSTONE_BODY"], out / "_model_body.stl")
    write_stl(parts["KEYSTONE_LID"], out / "_model_lid.stl")
    render_png(out, w, out / "keystone_front.png", (62, 0, 235), wires_on=False)
    render_png(out, w, out / "keystone_rear.png", (115, 0, 45))
    section_png(parts["KEYSTONE_BODY"], parts["KEYSTONE_LID"], w, out / "keystone_section.png")
    for p in ("body", "lid"):
        (out / ("_model_" + p + ".stl")).unlink()
    print("Wrote previews")


if __name__ == "__main__":
    main()
