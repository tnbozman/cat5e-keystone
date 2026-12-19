"""signal_analysis.py - Cat5e crosstalk and return loss of the printed keystone, from its geometry.

    python tools/signal_analysis.py out/features.json out

Model
-----
Every stretch where the eight conductors run side by side is a uniform multiconductor transmission
line (MTL) segment. For each one we:
  1. place the 8 conductors in the cross-section (pitch, radius, dielectric underneath),
  2. compute the per-length inductance matrix (thin-wire log formula) and potential-coefficient matrix
     (with an image for a dielectric half-space under the wires: the PETG tongue, or insulation),
  3. project both onto the 4 differential pairs (T568B: 1-2, 3-6, 4-5, 7-8) to get 4x4 modal L and C,
  4. form the chain matrix exp(-[[0, jwL], [jwC, 0]] * length).
The segments are cascaded and turned into a 16-port S-matrix referenced to 100 ohm per pair, which gives
NEXT, FEXT and return loss for every pair and pair combination, 1-100 MHz.

The jack is measured the way the standard does it: mated with a plug, 100 ohm at both ends. The plug is
an assumed segment sized so that its own 3,6-4,5 NEXT is about 40.5 dB at 100 MHz (a typical Cat5e test
plug). That is an assumption, not a measurement, and the whole model is quasi-static and ignores
common-mode conversion, so treat results as +-3 dB guidance. Check a real print with a cable certifier.
"""
import argparse
import json
from pathlib import Path

import numpy as np
from scipy.linalg import expm

MU0 = 4e-7 * np.pi
EPS0 = 8.854e-12
Z0 = 100.0
PAIRS = [(1, 2), (3, 6), (4, 5), (7, 8)]
PAIR_NAMES = ["1,2", "3,6", "4,5", "7,8"]


# ---- Cat5e connecting hardware limits (TIA-568-B.2) ----
def lim_next(f):
    return np.minimum(43.0 - 20 * np.log10(f / 100e6), 65.0)


def lim_fext(f):
    return np.minimum(35.1 - 20 * np.log10(f / 100e6), 65.0)


def lim_rl(f):
    return np.where(f < 31.25e6, 30.0, 20.0 - 20 * np.log10(f / 100e6))


class Segment:
    """Eight parallel round conductors at (z, y) in metres, radius r, over a dielectric half-space y < 0
    of permittivity er_sub, in a medium of permittivity er_top."""

    def __init__(self, name, length, z, y, r, er_sub=1.0, er_top=1.0):
        self.name, self.length = name, length
        self.z, self.y, self.r = np.asarray(z, float), np.asarray(y, float), r
        self.er_sub, self.er_top = er_sub, er_top

    def modal_lc(self):
        n = 8
        L = np.zeros((n, n))
        P = np.zeros((n, n))
        K = (self.er_sub - self.er_top) / (self.er_sub + self.er_top)
        for i in range(n):
            for j in range(n):
                d = self.r if i == j else np.hypot(self.z[i] - self.z[j], self.y[i] - self.y[j])
                L[i, j] = MU0 / (2 * np.pi) * np.log(1 / d)
                img = 0.0
                if K != 0:   # image of j in the dielectric half-space y < 0
                    img = K * np.log(1 / np.hypot(self.z[i] - self.z[j], self.y[i] + self.y[j]))
                P[i, j] = (np.log(1 / d) - img) / (2 * np.pi * EPS0 * self.er_top)
        U = np.zeros((n, 4))
        for k, (a, b) in enumerate(PAIRS):
            U[a - 1, k], U[b - 1, k] = 1, -1
        Lm = U.T @ L @ U
        Cm = np.linalg.inv(U.T @ P @ U)
        return Lm, Cm

    def chain(self, w):
        Lm, Cm = self.modal_lc()
        A = np.block([[np.zeros((4, 4)), 1j * w * Lm], [1j * w * Cm, np.zeros((4, 4))]])
        return expm(-A * self.length)


def s_params(segments, f):
    """S-matrix (8x8 modal ports: 0-3 near end, 4-7 far end) per frequency."""
    out = []
    for fi in f:
        w = 2 * np.pi * fi
        Phi = np.eye(8, dtype=complex)
        for s in segments:
            Phi = s.chain(w) @ Phi
        F11, F12, F21, F22 = Phi[:4, :4], Phi[:4, 4:], Phi[4:, :4], Phi[4:, 4:]
        F21i = np.linalg.inv(F21)
        Z = np.block([[-F21i @ F22, -F21i], [F12 - F11 @ F21i @ F22, -F11 @ F21i]])
        I8 = np.eye(8)
        out.append((Z - Z0 * I8) @ np.linalg.inv(Z + Z0 * I8))
    return np.array(out)


def db(x):
    return -20 * np.log10(np.abs(x) + 1e-15)


# ---- Cross-sections ----
def coplanar(order, pitch, r, y):
    """Conductors side by side; order lists the pin at each position, left to right."""
    z = np.zeros(8)
    for pos, pin in enumerate(order):
        z[pin - 1] = (pos - 3.5) * pitch
    return z, np.full(8, y)


NATURAL = [1, 2, 3, 4, 5, 6, 7, 8]
SWAP45 = [1, 2, 3, 5, 4, 6, 7, 8]
SWAP_ALL = [2, 1, 3, 5, 4, 6, 8, 7]   # every pair reversed: the order the design uses


def plug_segment(length):
    # RJ45 plug blades: 1.02 mm pitch in a polycarbonate body (er ~3), modelled as round 0.3 mm wires
    z, y = coplanar(NATURAL, 1.02e-3, 0.15e-3, 1e-3)
    return Segment("plug", length, z, y, 0.15e-3, er_sub=3.0, er_top=3.0)


def contacts(length, pitch, d, er_petg):
    z, y = coplanar(NATURAL, pitch, d / 2, d / 2)
    return Segment("contacts", length, z, y, d / 2, er_sub=er_petg, er_top=1.0)


def buried(name, length, order, pitch, d, er):
    z, y = coplanar(order, pitch, d / 2, 0.0)
    return Segment(name, length, z, y, d / 2, er_sub=er, er_top=er)


def insulated(name, length, order, od, d, er_ins=2.3):
    # insulated conductors lying side by side, touching: pitch = insulation OD. The insulation and the
    # printed slot around them are approximated as a homogeneous medium of effective permittivity.
    z, y = coplanar(order, od, d / 2, 0.0)
    return Segment(name, length, z, y, d / 2, er_sub=1.6, er_top=1.6)


def tune_plug(f100=100e6, target=40.5):
    lo, hi = 0.5e-3, 20e-3
    for _ in range(40):
        mid = (lo + hi) / 2
        S = s_params([plug_segment(mid)], [f100])[0]
        if db(S[1, 2]) > target:
            lo = mid
        else:
            hi = mid
    return (lo + hi) / 2


def summary(name, S, f):
    """Worst margin to the Cat5e limits, and where."""
    rows = []
    worst = {"NEXT": (1e9, ""), "FEXT": (1e9, ""), "RL": (1e9, "")}
    for p in range(4):
        rl = db(S[:, p, p]) - lim_rl(f)
        k = np.argmin(rl)
        if rl[k] < worst["RL"][0]:
            worst["RL"] = (rl[k], f"pair {PAIR_NAMES[p]} at {f[k] / 1e6:.0f} MHz")
        for q in range(4):
            if q <= p:
                continue
            nx = db(S[:, p, q]) - lim_next(f)
            k = np.argmin(nx)
            if nx[k] < worst["NEXT"][0]:
                worst["NEXT"] = (nx[k], f"{PAIR_NAMES[p]} / {PAIR_NAMES[q]} at {f[k] / 1e6:.0f} MHz")
            fx = db(S[:, 4 + q, p]) - lim_fext(f)
            k = np.argmin(fx)
            if fx[k] < worst["FEXT"][0]:
                worst["FEXT"] = (fx[k], f"{PAIR_NAMES[p]} -> {PAIR_NAMES[q]} at {f[k] / 1e6:.0f} MHz")
    i100 = -1
    n3645 = db(S[i100, 1, 2])
    print(f"\n{name}")
    print(f"  3,6-4,5 NEXT at 100 MHz: {n3645:5.1f} dB (limit 43.0)")
    for k, (m, where) in worst.items():
        verdict = "PASS" if m >= 0 else "FAIL"
        print(f"  {k:4s} worst margin {m:+6.1f} dB  {verdict}  ({where})")
    return worst


def main():
    ap = argparse.ArgumentParser(description=__doc__, formatter_class=argparse.RawDescriptionHelpFormatter)
    ap.add_argument("features", nargs="?", default="out/features.json")
    ap.add_argument("out", nargs="?", default=None)
    ap.add_argument("--er-petg", type=float, default=2.6)
    ap.add_argument("--plug-next", type=float, default=40.5, help="assumed plug 3,6-4,5 NEXT at 100 MHz, dB")
    ap.add_argument("--od", type=float, default=0.95e-3, help="conductor insulation diameter, m")
    args = ap.parse_args()
    src = Path(args.features)
    out = Path(args.out) if args.out else src.parent
    out.mkdir(parents=True, exist_ok=True)
    w = json.loads(src.read_text())["wires"]
    mm = 1e-3
    d = w["d"] * mm
    pitch = abs(w["pins_z"][0] - w["pins_z"][1]) * mm
    rise = (w["root_top"] - w.get("slot_bottom", 0.0)) * mm
    l_contact = (w["peak_x"] - w["drop_x"]) * mm + rise
    l_groove_v1 = (w["body_l"] - w["drop_x"]) * mm   # v1: bare wires at contact pitch all the way back
    comp_l = w.get("comp_l", 0.0) * mm
    fan_l = w.get("fan_l", 0.0) * mm

    f = np.linspace(1e6, 100e6, 100)
    lp = tune_plug(target=args.plug_next)
    plug = plug_segment(lp)
    print(f"Plug model: {lp / mm:.1f} mm of 1.02 mm-pitch blades gives {args.plug_next} dB 3,6-4,5 NEXT at 100 MHz (assumed)")
    print(f"Jack contacts: {l_contact / mm:.1f} mm of bare {w['d']} mm wire at {pitch / mm:.2f} mm pitch on PETG (er {args.er_petg})")

    cases = {
        "Plug alone (reference)": [plug],
        "v1: bare wires in grooves (as first printed)": [
            plug, contacts(l_contact, pitch, d, args.er_petg), buried("grooves", l_groove_v1, NATURAL, pitch, d, 2.4)],
        "v2 wired in plain order (compensation skipped)": [
            plug, contacts(l_contact, pitch, d, args.er_petg),
            insulated("side by side", fan_l + comp_l, NATURAL, args.od, d)],
    }
    order = w.get("comp_order", SWAP_ALL)
    if comp_l > 0:
        cases[f"v2: + {comp_l / mm:.0f} mm compensation, pairs reversed (this design)"] = [
            plug, contacts(l_contact, pitch, d, args.er_petg),
            insulated("fan-out", fan_l, NATURAL, args.od, d), insulated("compensation", comp_l, order, args.od, d)]

    # Compensation length sweep: worst NEXT and return-loss margin over every pair, 8-100 MHz
    fs = np.array([8e6, 20e6, 40e6, 60e6, 80e6, 100e6])
    print("CompL sweep (worst NEXT margin / worst RL margin, dB):")
    for lc in np.arange(8, 21, 2) * mm:
        S = s_params([plug, contacts(l_contact, pitch, d, args.er_petg), insulated("f", fan_l, NATURAL, args.od, d),
                      insulated("c", lc, SWAP_ALL, args.od, d)], fs)
        nx = min((db(S[:, p, q]) - lim_next(fs)).min() for p in range(4) for q in range(p + 1, 4))
        rl = min((db(S[:, p, p]) - lim_rl(fs)).min() for p in range(4))
        print(f"  {lc / mm:4.0f} mm: {nx:+5.1f} / {rl:+5.1f}")

    results = {}
    for name, segs in cases.items():
        S = s_params(segs, f)
        results[name] = S
        summary(name, S, f)

    plot(results, f, out / "signal_analysis.png")
    print("\nWrote", out / "signal_analysis.png")


def plot(results, f, path):
    import matplotlib
    matplotlib.use("Agg")
    import matplotlib.pyplot as plt

    fm = f / 1e6
    fig, axs = plt.subplots(1, 3, figsize=(15, 4.8), dpi=120)
    cols = ["#999999", "#d62728", "#ff7f0e", "#2ca02c", "#1f77b4"]
    for (name, S), c in zip(results.items(), cols):
        axs[0].plot(fm, db(S[:, 1, 2]), color=c, label=name)
        worst_other = np.min([db(S[:, p, q]) for p in range(4) for q in range(p + 1, 4) if (p, q) != (1, 2)], axis=0)
        axs[1].plot(fm, worst_other, color=c)
        axs[2].plot(fm, np.min([db(S[:, p, p]) for p in range(4)], axis=0), color=c)
    axs[0].plot(fm, lim_next(f), "k--", label="Cat5e limit")
    axs[1].plot(fm, lim_next(f), "k--")
    axs[2].plot(fm, lim_rl(f), "k--")
    titles = ["NEXT, pairs 3,6 / 4,5 (dB, higher is better)", "NEXT, worst of the other 5 combinations",
              "Return loss, worst pair (dB, higher is better)"]
    for ax, t in zip(axs, titles):
        ax.set_title(t, fontsize=10)
        ax.set_xlabel("MHz")
        ax.grid(alpha=0.3)
        ax.set_ylim(15, 80)
    axs[0].legend(fontsize=7, loc="upper right")
    fig.suptitle("Printed keystone, mated with a Cat5e plug: quasi-static MTL model (guidance, +-3 dB)", fontsize=11)
    fig.tight_layout()
    fig.savefig(path)
    plt.close(fig)


if __name__ == "__main__":
    main()
