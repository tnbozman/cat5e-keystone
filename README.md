# cat5e-keystone

A 3D-printed RJ45 keystone jack for Cat5e and gigabit Ethernet that uses **the cable's own solid conductors as the contacts**. You don't buy any parts: two printed pieces, the cable, and a cable tie.

<p align="center">
  <img src="out/keystone_front.png" alt="The printed keystone: RJ45 opening with the eight-wire comb, latch arm on top" width="420">
  <img src="out/keystone_section.png" alt="Section through pin 4 showing the wire path, comb and spring tongue" width="520">
</p>

It is built CAD-as-code, the same way as [PineTree](https://github.com/tnbozman/pine-tree): the design lives in C#, `--preview` checks it without SOLIDWORKS, and SOLIDWORKS only draws the parts and writes the files.

## How it works

- **Contacts.** Each solid conductor turns up through a comb at the front, then lies in its own seating groove along a printed spring tongue. It rises over a bump, and its tip is bent down and pushed 1.3 mm into a blind **setting hole** behind the bump, so it's held at both ends and can't spring out or drift sideways. When a plug goes in, its blades press on the wires and the tongue flexes down, which keeps the contact pressure. Copper alone would bend and stay bent after one plug.
- **Comb at 1.02 mm pitch.** The body prints on its side, so the slots that keep the eight wires apart are set by layer height (0.12 mm), not by nozzle width.
- **Wires stay below the floor** until the last 3 mm, so the solid back half of the plug slides over them. Only the bump reaches up into the plug's contact slots.
- **Keystone fit.** The face is 14.5 × 16.0 mm and it clips into the standard 14.9 × 19.2 mm cutout. It has a hook at the bottom front, a flexing latch arm on top, and shoulders behind the plate (the lid forms the bottom one).
- **Gigabit: crosstalk compensation.** Under the body, the insulated wires lie flat for 18 mm with **every pair reversed** (orange, white-orange, white-green, white-blue, blue, green, brown, white-brown). That puts pin 3 next to 5 and pin 6 next to 4, the opposite of the plug and the contacts, so the crosstalk it makes cancels theirs. This is how commercial Cat5e jacks work, done with wire order instead of a PCB. See [Signal analysis](#signal-analysis-gigabit).
- **Lid.** The lid press-fits on four pegs and closes the wire channels under the body. A cable tie through the cradle holds the jacket.

## Quick start

### Print it now (no SOLIDWORKS)

`out/keystone_body.stl` and `out/keystone_lid.stl` are already oriented for printing.

| | Setting |
| --- | --- |
| Material | **PETG** (PLA works, but the spring tongue will take a set over time) |
| Nozzle | **0.4 mm** (the stock one). The body's thinnest walls in the print plane are 0.63 mm, at least 1.5 lines. A 0.6 mm nozzle is too coarse: `--Nozzle 0.6` makes the checks refuse it. |
| Layer height | **0.12 mm** (the comb ribs are 0.4 mm, about 3 layers) |
| Body | On its side as exported. The face with the slot in it goes on the bed, so the tongue starts on the bed. No supports. |
| Lid | Flat as exported |
| Walls / infill | 3 walls, 40 % infill (most of it is walls anyway) |
| Bambu Studio, P1S | 0.4 mm nozzle, 0.12 mm Fine profile, Generic PETG, supports off |

**Print one body first and test the fit** before wiring: it should click into your faceplate or patch panel, and an RJ45 plug should latch and pull out with the clip pressed. See [Tuning](#tuning) if either doesn't.

### Change the design

```bash
# Any OS with the .NET 10 SDK: check a size and write out/features.json
dotnet run --project preview -- out --preview --PlateT 1.6

# Build the STLs and preview images from out/features.json
pip install manifold3d numpy matplotlib     # plus OpenSCAD on the PATH for the 3D previews
python tools/render_stl.py out/features.json out
```

### Build it in SOLIDWORKS (Windows)

You need the .NET 10 SDK and SOLIDWORKS. As with PineTree, start SOLIDWORKS yourself, then

```powershell
dotnet build -c Release
.\bin\Release\net10.0-windows\KeystoneBuilder.exe D:\Projects\keystone\out
```

It writes `KEYSTONE_BODY.SLDPRT`, `KEYSTONE_LID.SLDPRT`, `KEYSTONE.SLDASM` and an `.STL` of each part. The STLs come out in model position, so in the slicer lay the body on its slotted side face and the lid flat. Before saving, each part's bounding box is checked against the C# geometry. The program also prints each part's volume, so you can compare it with `render_stl.py` (body 5.470 cm³, lid 0.380 cm³ at the defaults).

> **Not yet run in SOLIDWORKS.** `SwBuilder.cs` compiles against the SOLIDWORKS interop. The only errors are `FeatureCut4` and `Extension.SaveAs3`, which the old interop package I compiled against doesn't have. Those are the same calls TreeBuilder uses in R2026x. The build is .NET 10 (`net10.0-windows`), set up like home-lab-rack's working `RackBuilder.csproj`: the same interop references, the R2027x API path, and the same COM call in place of `Marshal.GetActiveObject`, which .NET 10 no longer has. Everything else follows TreeBuilder's tested patterns. The new part is offset reference planes (see below). If a call fails, the STLs above don't depend on it.

## Signal analysis (gigabit)

Gigabit (1000BASE-T) needs a Cat5e channel. It uses all four pairs at the same time, up to about 80 MHz. The target is Cat5e connecting hardware, measured the way the standard measures it: mated with a plug, 100 Ω each end.

| | Cat5e limit at 100 MHz |
| --- | --- |
| NEXT | ≥ 43 dB (43 − 20·log(f/100)) |
| FEXT | ≥ 35.1 dB |
| Return loss | ≥ 20 dB (30 dB up to 31.25 MHz) |
| Insertion loss | ≤ 0.4 dB |

`tools/signal_analysis.py` reads the geometry from `features.json`. It models every stretch where the eight conductors run side by side as a coupled multiconductor transmission line:
- inductance and capacitance matrices per unit length, with the PETG or the insulation under the wires
- projected onto the four pairs
- cascaded into a 16-port S-matrix

```bash
pip install numpy scipy matplotlib
python tools/signal_analysis.py out/features.json out
```

![NEXT and return loss of the three designs against the Cat5e limits](out/signal_analysis.png)

| Design (mated with a plug) | 3,6-4,5 NEXT at 100 MHz | Worst NEXT margin | Worst RL margin |
| --- | --- | --- | --- |
| Plug alone (reference) | 40.5 dB | −2.5 dB | +13 dB |
| v1: bare wires in grooves | 26.0 dB | **−17 dB** | +0.4 dB |
| v2 wired in plain order | 26.5 dB | **−17 dB** | 0 dB |
| **v2, 18 mm compensation (this design)** | **47.9 dB** | **+4.9 dB** | **0 dB** |

What it shows:
- **A plug on its own already fails Cat5e NEXT.** A Cat5e jack has to cancel the plug's crosstalk as well as its own. Shortening the untwisted length can't fix that by itself, so v2 adds compensation.
- **The compensation clears NEXT on all six pair combinations, with about 5 dB to spare.** In the sweep, 16 mm gives +1.3 dB and 20 mm gives +7.7 dB of NEXT margin but fails return loss. 18 mm is the balance point.
- **Return loss sits right on the limit** above 30 MHz. The cause is pair 3,6, which every RJ45 splits around 4,5. The contacts make it high impedance, and wiring order doesn't change that much. A two-stage compensation (8 mm with 3-6 side by side, then 10 mm reversed) models at +1.5 dB on both NEXT and return loss, at the cost of fiddlier wiring.
- **The model is guidance (±3 dB), not a certification.** It's quasi-static, it ignores common-mode conversion, and the plug is an assumed typical Cat5e plug (`--plug-next`, default 40.5 dB). The real test is a link test: run `iperf3` both ways for a few minutes and check the switch's error counters, or use a cable certifier if you can borrow one.
- **Gigabit is forgiving.** 1000BASE-T PHYs cancel echo and NEXT digitally, and they usually run happily on links that fail certification by a few dB. The jump from v1 (−17 dB) to v2 (+5 dB) is what matters.

## Wiring (T568B)

Looking into the jack with the clip slot on top, **pin 1 is on the right**. Pin 8 is on the same side as the slot in the body's side wall.

| Pin | Colour | | Pin | Colour |
| --- | --- | --- | --- | --- |
| 1 | white-orange | | 5 | white-blue |
| 2 | orange | | 6 | green |
| 3 | white-green | | 7 | white-brown |
| 4 | blue | | 8 | brown |

1. Strip about 45 mm of jacket. Keep the pairs twisted up to the back of the body, about 23 mm behind the comb.
2. Strip each conductor's insulation back **15 mm** from its end. Only the part from the comb forward is bare. Straighten the copper by pulling it through closed pliers.
3. Turn the body upside down. Lay the insulated wires **flat and side by side** in the compensation slot, in this order starting from the pin 1 side (the side without the window in the wall):

   **orange, white-orange, white-green, white-blue, blue, green, brown, white-brown**

   That's T568B with each pair reversed. Neighbouring wires then cross over in the short pocket just behind the comb, and each bare end goes up through its own comb slot into the opening.
4. From the front, use a small flat screwdriver to fold each end back along the tongue and press it into its seating groove, below the floor. Run it up the ramp, over the bump, and bend the last 1.5 mm straight down just behind the bump. Push that tip into its setting hole until the bend sits on the bump, using the screwdriver tip. It's a snug fit (0.56 mm hole on 0.51 mm wire).
5. Press the lid on (pegs into holes) and tie the jacket into the cradle through the notch underneath.
6. **Test with a cable tester before mounting**, and plug and unplug a few times. Every wire should sit in its own comb slot and notch, and none should touch its neighbour. Then run a gigabit link test (see above).

## Tuning

Every number is a `--Name value` option (see `class Cfg` in `src/Design.cs`), and every run prints the full parameter list. The usual ones:

| Problem | Option (default) |
| --- | --- |
| Loose or tight in the faceplate | `--PlateT` (2.0) is the plate thickness it clips over. Measure yours. `--W` (14.5) is the width. |
| Latch won't click, or won't release | `--CatchH` (1.4), `--ArmGap` (1.7), `--ArmT` (1.2) |
| Plug too tight or loose side to side | `--PlugW` (11.8) |
| Plug won't latch | `--LipL` (2.6), `--LatchFrontH` (1.5), `--CavDepth` (16) |
| Intermittent contact | `--TongueRise` (1.0) raises the contact bump. `--TongueT` (0.9) stiffens the spring. |
| Wire tips loose in their setting holes | `--SetW` (0.56). Go down to 0.52 for a tighter grip. |
| 23 AWG Cat6 conductors | `--WireD 0.57 --GrooveW 0.65 --InsOD 1.05` |
| Different insulation thickness | `--InsOD` (0.95). Re-run the signal analysis, which may suggest a different `--CompL`. |
| Thicker cable | `--CableD` (5.6) |

The program refuses sizes that can't work, and gives a plain reason: comb ribs under 0.3 mm, a catch that won't hold or can't pass the cutout, a tongue that bottoms out before it is pushed far enough, a spring strain over 3 %, lid pegs hitting the grooves, and so on.

## How the code is laid out

| File | What it does |
| --- | --- |
| `src/Design.cs` | `Cfg` (every parameter, `--option` parsing by reflection), the geometry, the checks, and the JSON writer. No SOLIDWORKS here. |
| `src/Program.cs` | Entry point: parameters, then geometry, then checks, then preview or build |
| `src/SwBuilder.cs` | SOLIDWORKS: parts, assembly, STL export. Compiled only in the Windows build (`#if SOLIDWORKS`). |
| `KeystoneBuilder.csproj` | Windows build: .NET 10 (`net10.0-windows`), x64, with the interop references |
| `preview/KeystonePreview.csproj` | Cross-platform build of the same source, without SOLIDWORKS |
| `tools/render_stl.py` | Builds the STLs and preview images from `features.json` |
| `tools/signal_analysis.py` | Crosstalk and return-loss model from `features.json`, compared with the Cat5e limits |

**One feature list, two renderers.** Every solid is a *slab*: an XY polygon extruded symmetrically by a width about the plane Z = Zc, applied in order as an add or a cut. SOLIDWORKS draws that list (`SwBuilder.cs`), and so does `render_stl.py`, so the STLs you print match the SOLIDWORKS parts by construction.

Coordinates (mm): X is depth with the front face at 0, Y is up from the underside of the body, and Z is across the width, symmetric about 0.

**What's new compared with TreeBuilder.** Slabs off the centre plane (the eight wire grooves, the pegs, the tongue) are sketched on reference planes offset from Front, and every extrude and cut is mid-plane, so no feature can go the wrong way. Each new plane's position is read back and the plane is flipped if needed. Sketch points go through `ModelToSketchTransform`, so the orientation of an offset plane can't shift the geometry either.

## Limits

- **Not a certified Cat5e jack.** It's designed to Cat5e with a model, not measured (see [Signal analysis](#signal-analysis-gigabit)). Test each link at gigabit before you rely on it.
- **Wire order matters for gigabit.** If you lay the wires in plain T568B order under the body, it still works electrically, but crosstalk is about 17 dB worse than Cat5e.
- **Bare copper contacts** will tarnish over the years. Re-terminating means cutting the wire back and doing it again.
- Plug and keystone sizes are the standard ones (plug 11.68 mm wide, contact pitch 1.02 mm, cutout 14.9 × 19.2 mm). Plugs and plates vary, which is what the test print and the options are for.
