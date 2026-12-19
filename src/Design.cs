// Design.cs - the whole keystone design in plain C#: parameters, geometry, checks and outputs.
// No SOLIDWORKS here, so it builds and runs anywhere (see preview/KeystonePreview.csproj).
//
// Coordinates (mm), the same in SOLIDWORKS and in the JSON:
//   X  depth: the front face of the keystone is X = 0, the back is +X
//   Y  up:    Y = 0 is the underside of the jack body (it sits on the bottom edge of the plate cutout)
//   Z  across: the module is symmetric about Z = 0. +Z is on your right as you look into the jack.
//
// Every solid is a Slab: a polygon in the XY plane, extruded symmetrically by W about the plane Z = Zc.
// Features are applied in order (add, then cut, then add ...). The SOLIDWORKS builder and the Python
// STL renderer both read this one list, so the two can never disagree.
//
// Printing: on its side (Z vertical). The comb that keeps the eight wires 1.02 mm apart is then set by
// layer height, not nozzle width, and the latch arm and spring tongue flex in the plane of the layers.

using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Text;

namespace Keystone
{
    // All sizes in mm. Every double field can be overridden on the command line: --Name value or --Name=value.
    class Cfg
    {
        // ---- Keystone envelope (face 14.5 x 16.0, plate cutout 14.9 x 19.2) ----
        public double W = 14.5;          // body width
        public double FaceH = 16.0;      // body height under the latch arm
        public double CutoutW = 14.9;    // faceplate / patch panel cutout, for checks only
        public double CutoutH = 19.2;
        public double PlateT = 2.0;      // thickest plate it must clip into (thinner plates are fine, slightly looser)
        public double HookL = 1.4;       // front hook and catch, in front of the plate
        public double Step = 1.5;        // how far the bottom hook and lid stand proud of the body
        public double BodyL = 26.0;      // front face to the back of the body
        // ---- Latch arm on top ----
        public double ArmT = 1.2;        // arm thickness
        public double ArmGap = 1.7;      // gap under the arm (room to flex)
        public double ArmL = 12.0;       // free length of the arm
        public double CatchH = 1.4;      // catch and shoulder height above the arm
        public double ShoulderL = 2.5;   // shoulder behind the plate
        // ---- RJ45 opening (plug 11.68 wide) ----
        public double PlugW = 11.8;      // opening width
        public double PlugH = 6.8;       // opening height, contacts at the bottom
        public double CavDepth = 16.0;   // how deep the plug goes
        public double LatchW = 6.8;      // slot for the plug's clip, on top
        public double LatchFrontH = 1.5; // slot height through the front lip
        public double LipL = 2.6;        // front lip the plug's clip catches behind
        public double LatchPocketH = 2.6;// slot height behind the lip
        public double FloorTop = 3.6;    // underside of the opening
        // ---- Contacts: the cable's own solid conductors ----
        public double Nozzle = 0.4;      // printer nozzle: walls in the print plane must be at least 1.5 lines of it
        public double Pitch = 1.02;      // RJ45 contact pitch
        public double WireD = 0.51;      // 24 AWG solid; use 0.57 for 23 AWG Cat6
        public double GrooveW = 0.62;    // comb slot width
        public double GrooveD = 0.65;    // depth of the wire channels under the body (the lid recesses add to it)
        // ---- Gigabit: crosstalk compensation (see tools/signal_analysis.py) ----
        public double InsOD = 0.95;      // conductor insulation diameter (Cat5e 24 AWG: 0.9-1.0)
        public double FanL = 2.0;        // zone behind the comb where neighbouring wires cross into comb order
        public double CompL = 18.0;      // compensation section: insulated wires side by side, each pair reversed
        public double FanRecess = 0.8;   // lid recess under the fan-out and transition zones (wires cross there)
        public double CompRecess = 0.4;  // lid recess under the compensation section (one flat layer of wires)
        public double DropX = 0;         // 0 = auto: front of the slots where wires turn up into the opening (behind the plate)
        public double DropL = 0.8;
        public double StripL = 0.8;      // solid floor between the comb and the tongue root
        public double TongueEnd = 14.4;  // free end of the spring tongue, from the front face
        public double TongueT = 0.9;     // spring tongue thickness
        public double TongueRise = 1.0;  // contact bump above the floor, unloaded
        public double RampL = 2.0;       // length of the ramp up to the contact bump
        public double TongueBotRise = 0.4; // underside of the tongue rises this much to the tip (room to flex)
        public double WellFloor = 1.3;   // bottom of the pocket the tongue flexes into
        public double Clear = 0.5;       // clearance round the tongue
        public double NotchL = 1.4;      // tongue behind the contact bump, where the setting holes are
        public double SeatD = 0.2;       // wires sit in grooves this deep along the tongue
        public double SetDepth = 1.3;    // blind setting hole each wire tip is pushed into
        public double SetW = 0.56;       // setting hole across the wire (snug on 0.51 wire)
        public double SetL = 0.6;        // setting hole along the wire
        public double SetGap = 0.15;     // from the contact bump to the setting hole
        public double BladeRecess = 0.35;// how far the plug's blades sit inside its slots
        // ---- Lid (covers the wire grooves, forms the bottom shoulder) ----
        public double PegS = 1.8;        // square pegs on the body
        public double PegL = 1.3;
        public double PegFit = 0.12;     // lid hole = peg + this (press fit)
        public double PegZ = 5.6;
        // ---- Cable cradle ----
        public double CradleL = 9.0;
        public double CableD = 5.6;      // cable jacket diameter
        public double ZipW = 3.0;        // cable tie width
        public double ZipD = 1.0;

        public bool Preview;
        public string Json;

        public double Drop0 => DropX > 0 ? DropX : HookL + PlateT;
        public double TongueX0 => Drop0 + DropL + StripL;
        public double ArmTop => FaceH + ArmGap + ArmT;
        public double CatchTop => ArmTop + CatchH;
        public double WellW => 8 * Pitch + 2 * 0.6;
        // Wires stay below the floor until the ramp, so the solid back half of the plug slides over them.
        public double BedTop => FloorTop - WireD - 0.05;    // wire bed between the comb and the tongue
        public double RootTop => BedTop + SeatD;            // tongue top; the wire sits SeatD down in its groove
        public double SetX0 => PeakX + SetGap;
        public double RootBot => RootTop - TongueT;
        public double PeakX => TongueEnd - NotchL;          // contact point
        public double RampX => PeakX - RampL;
        public double TipTop => FloorTop + TongueRise;
        public double TongueW => WellW - 2 * Clear;
        public double ChanW => Math.Max(CableD + 0.6, 8 * Pitch + 0.6);
        public double FanW => 8 * Pitch + GrooveW;
        public double CompW => 8 * InsOD + 0.3;
        public double TransW => 2 * (PegZ - PegS / 2) - 0.6;
        public double FanX0 => Drop0 + DropL;
        public double CompX0 => FanX0 + FanL;
        public double CompX1 => CompX0 + CompL;
        // Wire order across the compensation section, from +Z (pin 1 side) to -Z: every pair reversed.
        // That puts pin 3 next to 5, 6 next to 4, 1 next to 3 and 8 next to 6: the opposite of the plug
        // and contacts, so its crosstalk cancels theirs.
        public static readonly int[] CompOrder = { 2, 1, 3, 5, 4, 6, 8, 7 };
        public double RoofT => FaceH - (FloorTop + PlugH + LatchPocketH);
        // Z of contact k (1..8). Looking into the jack with the clip slot on top, pin 1 is on the right (+Z).
        public double PinZ(int k) => (4.5 - k) * Pitch;

        // Returns the output folder if one was given. Throws ArgumentException on a bad option.
        public string Parse(string[] args)
        {
            string dir = null;
            var fields = GetType().GetFields(BindingFlags.Public | BindingFlags.Instance)
                .Where(f => f.FieldType == typeof(double)).ToDictionary(f => f.Name.ToLowerInvariant());
            for (int i = 0; i < args.Length; i++)
            {
                string a = args[i];
                if (!a.StartsWith("--")) { dir = a; continue; }
                string key = a.Substring(2), val = null;
                int eq = key.IndexOf('=');
                if (eq >= 0) { val = key.Substring(eq + 1); key = key.Substring(0, eq); }
                string k = key.ToLowerInvariant();
                if (k == "preview") { Preview = true; continue; }
                if (k == "json") { Json = val ?? Next(args, ref i, key); continue; }
                FieldInfo f;
                if (!fields.TryGetValue(k, out f))
                    throw new ArgumentException("unknown option --" + key + ". Valid: --preview, --json <file>, " +
                        string.Join(", ", fields.Values.Select(x => "--" + x.Name)));
                string s = val ?? Next(args, ref i, key);
                double d;
                if (!double.TryParse(s, NumberStyles.Float, CultureInfo.InvariantCulture, out d))
                    throw new ArgumentException("--" + key + " needs a number, got '" + s + "'");
                f.SetValue(this, d);
            }
            return dir;
        }

        static string Next(string[] a, ref int i, string key)
        {
            if (i + 1 >= a.Length) throw new ArgumentException("--" + key + " needs a value");
            return a[++i];
        }

        public void Print()
        {
            Console.WriteLine("Parameters (mm):");
            var fs = GetType().GetFields(BindingFlags.Public | BindingFlags.Instance).Where(f => f.FieldType == typeof(double)).ToList();
            for (int i = 0; i < fs.Count; i += 4)
                Console.WriteLine("  " + string.Join("  ", fs.Skip(i).Take(4).Select(f =>
                    (f.Name + " " + F((double)f.GetValue(this))).PadRight(20))));
            Console.WriteLine("Derived: comb at X " + F(Drop0) + ", tongue X " + F(TongueX0) + ".." + F(TongueEnd) +
                ", arm top " + F(ArmTop) + ", catch top " + F(CatchTop) + ", roof " + F(RoofT));
        }

        public static string F(double v) => v.ToString("0.###", CultureInfo.InvariantCulture);
    }

    class Slab
    {
        public string Label;
        public bool Cut;
        public double Zc, Width;          // slab centred on Z = Zc, Width thick
        public List<double[]> Pts = new List<double[]>();   // XY polygon, counter-clockwise
    }

    class PartDef
    {
        public string Name, Description;
        public List<Slab> Features = new List<Slab>();
        public Dictionary<string, string> Props = new Dictionary<string, string>();
    }

    static class Design
    {
        static Slab Rect(string label, bool cut, double x0, double y0, double x1, double y1, double zc, double w)
        {
            var f = new Slab { Label = label, Cut = cut, Zc = zc, Width = w };
            f.Pts.Add(new[] { x0, y0 }); f.Pts.Add(new[] { x1, y0 }); f.Pts.Add(new[] { x1, y1 }); f.Pts.Add(new[] { x0, y1 });
            return f;
        }

        static Slab Poly(string label, bool cut, double zc, double w, params double[] xy)
        {
            var f = new Slab { Label = label, Cut = cut, Zc = zc, Width = w };
            for (int i = 0; i < xy.Length; i += 2) f.Pts.Add(new[] { xy[i], xy[i + 1] });
            return f;
        }

        public static List<PartDef> Build(Cfg c)
        {
            const double e = 0.01;   // overlap so cuts don't leave zero-thickness skins
            double W = c.W, wide = W + 2;
            var body = new PartDef { Name = "KEYSTONE_BODY", Description = "Keystone body, print on its side (PETG)" };
            var b = body.Features;

            // Main block with the front hook below it.
            b.Add(Poly("body", false, 0, W,
                0, -c.Step, c.HookL, -c.Step, c.HookL, 0, c.BodyL, 0, c.BodyL, c.ArmTop, 0, c.ArmTop));
            // Cable cradle behind the body.
            b.Add(Rect("cradle", false, c.BodyL - e, -c.Step, c.BodyL + c.CradleL, c.CableD - 0.5, 0, W));
            // Free the latch arm: gap under it, open at the front.
            b.Add(Rect("arm gap", true, -1, c.FaceH, c.ArmL, c.FaceH + c.ArmGap, 0, wide));
            // Catch (in front of the plate, ramped so it rides through the cutout) and shoulder (behind the plate).
            b.Add(Poly("catch", false, 0, W, 0, c.ArmTop - e, c.HookL, c.ArmTop - e, c.HookL, c.CatchTop, 0.15, c.ArmTop + 0.25));
            double sh0 = c.HookL + c.PlateT;
            b.Add(Rect("shoulder", false, sh0, c.ArmTop - e, sh0 + c.ShoulderL, c.CatchTop, 0, W));

            // RJ45 opening, then the plug-clip slot (shallow through the lip, deeper behind it).
            double top = c.FloorTop + c.PlugH;
            b.Add(Rect("plug opening", true, -1, c.FloorTop, c.CavDepth, top, 0, c.PlugW));
            b.Add(Poly("clip slot", true, 0, c.LatchW,
                -1, top - e, c.CavDepth, top - e, c.CavDepth, top + c.LatchPocketH, c.LipL, top + c.LatchPocketH,
                c.LipL, top + c.LatchFrontH, -1, top + c.LatchFrontH));

            // Pocket for the spring tongue. It opens through the -Z side wall so the tongue starts on the
            // print bed instead of hanging in the air.
            double wz1 = c.WellW / 2, wz0 = -W / 2 - 1;
            b.Add(Rect("tongue pocket", true, c.TongueX0, c.WellFloor, c.TongueEnd + c.Clear, c.FloorTop + e,
                       (wz0 + wz1) / 2, wz1 - wz0));
            // Wire bed in front of the tongue: lowered so the wires sit below the floor.
            b.Add(Rect("wire bed", true, c.Drop0, c.BedTop, c.TongueX0 + e, c.FloorTop + e, 0, c.WellW));
            // Spring tongue: rooted at the front, flat (wires recessed), then a ramp up to the contact bump.
            double tz1 = c.TongueW / 2, tz0 = -W / 2;
            double tipTop = c.TipTop;
            b.Add(Poly("spring tongue", false, (tz0 + tz1) / 2, tz1 - tz0,
                c.TongueX0 - e, c.RootBot, c.TongueEnd, c.RootBot + c.TongueBotRise, c.TongueEnd, tipTop,
                c.PeakX, tipTop, c.RampX, c.RootTop, c.TongueX0 - e, c.RootTop));
            // Where the tongue runs past the wires, under the edge of the plug, keep it below the floor,
            // so the plug presses on the wires and not on the tongue.
            double ez1 = -(8 * c.Pitch) / 2 - 0.25;
            b.Add(Rect("tongue edge relief", true, c.TongueX0, c.FloorTop - 0.15, c.TongueEnd + 1, c.FloorTop + c.TongueRise + 1,
                       (tz0 - 1 + ez1) / 2, ez1 - (tz0 - 1)));

            // Per contact: comb slot up into the opening, notch in the tongue tip.
            for (int k = 1; k <= 8; k++)
            {
                double z = c.PinZ(k);
                b.Add(Rect("wire " + k + " comb slot", true, c.Drop0, -1, c.FanX0 + e, c.FloorTop + e, z, c.GrooveW));
                // Seating groove along the tongue, so the plug can't push a wire sideways.
                b.Add(Poly("wire " + k + " seat", true, z, c.GrooveW,
                    c.TongueX0 - 0.1, c.RootTop - c.SeatD, c.RampX, c.RootTop - c.SeatD, c.PeakX, tipTop - c.SeatD,
                    c.SetX0, tipTop - c.SeatD, c.SetX0, tipTop + 1, c.TongueX0 - 0.1, tipTop + 1));
                // Blind setting hole behind the bump: the wire tip is bent down and pushed in.
                b.Add(Rect("wire " + k + " setting hole", true, c.SetX0, tipTop - c.SetDepth, c.SetX0 + c.SetL, tipTop + 1, z, c.SetW));
            }
            // Under the body, front to back: fan-out zone (wires cross into comb order), compensation section
            // (one flat layer, each pair reversed), transition zone (twisted pairs come in from the cable).
            b.Add(Rect("fan-out zone", true, c.FanX0 - e, -1, c.CompX0 + e, c.GrooveD, 0, c.FanW));
            b.Add(Rect("compensation slot", true, c.CompX0, -1, c.CompX1 + e, c.GrooveD, 0, c.CompW));
            b.Add(Rect("transition zone", true, c.CompX1, -1, c.BodyL + e, c.GrooveD, 0, c.TransW));

            // Cradle: channel for the cable, notch underneath for a cable tie.
            b.Add(Rect("cable channel", true, c.BodyL, 0, c.BodyL + c.CradleL + 1, c.CableD + 5, 0, c.ChanW));
            double zx = c.BodyL + c.CradleL / 2;
            b.Add(Rect("tie notch", true, zx - c.ZipW / 2, -c.Step - 1, zx + c.ZipW / 2, -c.Step + c.ZipD, 0, wide));

            // Pegs that hold the lid.
            foreach (double px in PegXs(c))
                foreach (double pz in new[] { -c.PegZ, c.PegZ })
                    b.Add(Rect("lid peg", false, px - c.PegS / 2, -c.PegL, px + c.PegS / 2, e, pz, c.PegS));

            var lid = new PartDef { Name = "KEYSTONE_LID", Description = "Wire lid, press-fits under the body (print flat)" };
            lid.Features.Add(Rect("lid", false, sh0, -c.Step, c.BodyL, 0, 0, W));
            lid.Features.Add(Rect("fan-out recess", true, c.Drop0 - 0.2, -c.FanRecess, c.CompX0 + e, 1, 0, c.FanW));
            lid.Features.Add(Rect("compensation recess", true, c.CompX0, -c.CompRecess, c.CompX1 + e, 1, 0, c.CompW));
            lid.Features.Add(Rect("transition recess", true, c.CompX1, -c.FanRecess, c.BodyL + 1, 1, 0, c.TransW));
            double hs = c.PegS + c.PegFit;
            foreach (double px in PegXs(c))
                foreach (double pz in new[] { -c.PegZ, c.PegZ })
                    lid.Features.Add(Rect("peg hole", true, px - hs / 2, -c.Step - 1, px + hs / 2, 1, pz, hs));

            foreach (var p in new[] { body, lid })
            {
                p.Props["Description"] = p.Description;
                p.Props["Material"] = "PETG";
            }
            body.Props["Print"] = "On its side, 0.12 mm layers, no supports";
            lid.Props["Print"] = "Flat, 0.12 mm layers";
            return new List<PartDef> { body, lid };
        }

        public static double[] PegXs(Cfg c) => new[] { c.HookL + c.PlateT + 2.2, c.BodyL - 2.2 };

        // Refuse designs that can't work; warn on soft limits. Returns false if anything is refused.
        public static bool Check(Cfg c)
        {
            var bad = new List<string>();
            var warn = new List<string>();
            double rib = c.Pitch - c.GrooveW;
            if (c.W > c.CutoutW - 0.2) bad.Add("body width " + Cfg.F(c.W) + " leaves under 0.2 mm in a " + Cfg.F(c.CutoutW) + " cutout");
            if (c.ArmTop > c.CutoutH - 0.1) bad.Add("arm top " + Cfg.F(c.ArmTop) + " won't fit the " + Cfg.F(c.CutoutH) + " cutout");
            if (c.CatchTop < c.CutoutH + 0.6) bad.Add("catch top " + Cfg.F(c.CatchTop) + " overlaps the cutout edge by under 0.6 mm: it won't hold");
            if (c.ArmGap < c.CatchTop - c.CutoutH + 0.3) bad.Add("arm can't flex far enough for the catch to pass (needs ArmGap >= " + Cfg.F(c.CatchTop - c.CutoutH + 0.3) + ")");
            if (c.RoofT < 1.0) bad.Add("roof over the clip slot is " + Cfg.F(c.RoofT) + " mm (min 1.0)");
            if (c.GrooveW < c.WireD + 0.05) bad.Add("comb slots " + Cfg.F(c.GrooveW) + " are too tight for " + Cfg.F(c.WireD) + " wire");
            if (rib < 0.3) bad.Add("comb ribs are " + Cfg.F(rib) + " mm (min 0.3)");
            if (c.PlugW < 11.7) bad.Add("opening narrower than an RJ45 plug (11.68)");
            if (c.TongueEnd + c.Clear > c.CavDepth - 1) bad.Add("tongue runs into the back of the opening");
            if (c.TongueEnd - c.TongueX0 < 6) bad.Add("tongue under 6 mm long: too stiff");
            if (c.WellFloor > c.RootBot - 0.3) bad.Add("no room under the tongue root to flex");
            if (c.WellFloor < c.GrooveD + 0.5) bad.Add("floor between the wire channels and the tongue pocket under 0.5 mm");
            if (c.CompX1 > c.BodyL - 1) bad.Add("compensation section (ends at " + Cfg.F(c.CompX1) + ") doesn't fit under the body: shorten CompL or lengthen BodyL");
            if (c.GrooveD + c.CompRecess < c.InsOD + 0.05) bad.Add("compensation slot too shallow for the insulated wires");
            if (c.GrooveD + c.CompRecess > 1.6 * c.InsOD) warn.Add("compensation slot deep enough for wires to stack: keep them in one flat layer");
            if (c.CompW / 2 > c.PegZ - c.PegS / 2 - 0.3 || c.FanW / 2 > c.PegZ - c.PegS / 2 - 0.3) bad.Add("lid pegs hit the wire channels");
            if (c.Step - c.FanRecess < 0.6) bad.Add("lid under 0.6 mm thick at the recesses");
            if (c.LipL >= c.CavDepth - 4) bad.Add("front lip too long for the plug clip to catch");
            if (c.PegZ + c.PegS / 2 > c.W / 2 - 0.5) bad.Add("lid pegs too close to the side");


            // Spring check: how far the plug pushes the tongue tip down, and the strain that makes in it.
            // The plug face sits on the floor and its blades are BladeRecess inside it.
            double defl = c.TongueRise - c.SeatD + c.WireD - c.BladeRecess;
            double len = c.PeakX - c.TongueX0;                    // root to contact point
            double strain = 1.5 * c.TongueT * defl / (len * len) * 100;
            double botAtPeak = c.RootBot + c.TongueBotRise * (c.PeakX - c.TongueX0) / (c.TongueEnd - c.TongueX0);
            Console.WriteLine("Contact: " + Cfg.F(len) + " mm spring, pushed down " + Cfg.F(defl) + " mm by the plug, peak strain " +
                strain.ToString("0.0", CultureInfo.InvariantCulture) + "%, " + Cfg.F(botAtPeak - defl - c.WellFloor) + " mm to spare underneath");
            if (botAtPeak - defl < c.WellFloor + 0.05) bad.Add("tongue bottoms out before it is pushed down far enough: lower WellFloor or raise TongueBotRise");
            if (c.RampX < c.TongueX0 + 3) bad.Add("ramp starts too near the tongue root");
            double holeX = c.SetX0 + c.SetL / 2;
            double botAtHole = c.RootBot + c.TongueBotRise * (holeX - c.TongueX0) / (c.TongueEnd - c.TongueX0);
            if (c.TipTop - c.SetDepth - botAtHole < 1.5 * c.Nozzle)
                bad.Add("only " + Cfg.F(c.TipTop - c.SetDepth - botAtHole) + " mm of tongue under the setting holes: reduce SetDepth");
            if (c.TongueEnd - c.SetX0 - c.SetL < 1.5 * c.Nozzle) bad.Add("wall behind the setting holes is under 1.5 nozzle lines: raise NotchL");
            if (c.SetW > c.WireD + 0.1) warn.Add("setting holes are loose on the wire");
            double thinnest = c.TongueT - c.TongueBotRise * (c.RampX - c.TongueX0) / (c.TongueEnd - c.TongueX0);
            // The body prints on its side, so X and Y thicknesses are extrusion widths, not layers.
            double minWall = 1.5 * c.Nozzle;
            if (thinnest < minWall) bad.Add("tongue is only " + Cfg.F(thinnest) + " mm thick where the ramp starts: under 1.5 lines of a " + Cfg.F(c.Nozzle) + " mm nozzle");
            if (c.WellFloor - c.GrooveD < minWall) bad.Add("floor under the tongue pocket is " + Cfg.F(c.WellFloor - c.GrooveD) + " mm: under 1.5 nozzle lines");
            if (c.StripL < 1.5 * c.Nozzle) bad.Add("strip between the comb and the tongue is under 1.5 nozzle lines");
            if (c.Nozzle > 0.45) warn.Add("a " + Cfg.F(c.Nozzle) + " mm nozzle can't hold the 1.02 mm comb and 0.6 mm tongue features well: use 0.4");
            if (defl < 0.2) bad.Add("contacts barely reach the plug blades (" + Cfg.F(defl) + " mm): raise TongueRise");
            if (strain > 3.0) bad.Add("tongue strain " + strain.ToString("0.0") + "% will take a set in PETG: make it longer or thinner, or lower TongueRise");
            else if (strain > 2.0) warn.Add("tongue strain " + strain.ToString("0.0") + "% is fine in PETG but high for PLA");
            if (rib < 0.4) warn.Add("comb ribs " + Cfg.F(rib) + " mm: print with 0.12 mm layers or finer");

            foreach (var w in warn) Console.WriteLine("WARNING: " + w);
            foreach (var r in bad) Console.WriteLine("REFUSED: " + r);
            return bad.Count == 0;
        }

        // Expected bounding box of a part, from its added features (the cuts never reach the outside here).
        public static double[] Bounds(PartDef p)
        {
            var adds = p.Features.Where(f => !f.Cut).ToList();
            return new[] {
                adds.Min(f => f.Pts.Min(q => q[0])), adds.Min(f => f.Pts.Min(q => q[1])), adds.Min(f => f.Zc - f.Width / 2),
                adds.Max(f => f.Pts.Max(q => q[0])), adds.Max(f => f.Pts.Max(q => q[1])), adds.Max(f => f.Zc + f.Width / 2) };
        }

        public static void PrintParts(Cfg c, List<PartDef> parts)
        {
            foreach (var p in parts)
            {
                var bx = Bounds(p);
                Console.WriteLine(p.Name + ": " + p.Features.Count + " features, " +
                    Cfg.F(bx[3] - bx[0]) + " x " + Cfg.F(bx[4] - bx[1]) + " x " + Cfg.F(bx[5] - bx[2]) + " mm (depth x height x width)");
            }
            string[] colour = { "", "white-orange", "orange", "white-green", "blue", "white-blue", "green", "white-brown", "brown" };
            Console.WriteLine("Wiring, T568B (looking into the jack, clip slot on top, pin 1 on the right):");
            for (int k = 1; k <= 8; k++)
                Console.WriteLine("  pin " + k + "  Z " + Cfg.F(c.PinZ(k)).PadLeft(6) + "  " + colour[k]);
            Console.WriteLine("Compensation section, " + Cfg.F(c.CompL) + " mm, wire order from the pin 1 side: " +
                string.Join(" ", Cfg.CompOrder.Select(k => colour[k])) + " (every pair reversed)");
            Console.WriteLine("Untwist the pairs from " + Cfg.F(c.BodyL - c.Drop0) + " mm behind the comb. Strip each conductor's insulation back " +
                Cfg.F(Math.Ceiling(c.BedTop + (c.PeakX - c.Drop0) + c.SetGap + c.SetDepth + 0.5)) + " mm from its end: bare copper only from the comb forward.");
        }

        public static void WriteJson(Cfg c, List<PartDef> parts, string path)
        {
            var s = new StringBuilder();
            Func<double, string> n = v => v.ToString("0.####", CultureInfo.InvariantCulture);
            s.Append("{\n  \"units\": \"mm\",\n  \"parts\": [\n");
            for (int i = 0; i < parts.Count; i++)
            {
                var p = parts[i];
                s.Append("    {\"name\": \"" + p.Name + "\", \"features\": [\n");
                for (int j = 0; j < p.Features.Count; j++)
                {
                    var f = p.Features[j];
                    s.Append("      {\"label\": \"" + f.Label + "\", \"cut\": " + (f.Cut ? "true" : "false") +
                        ", \"zc\": " + n(f.Zc) + ", \"width\": " + n(f.Width) + ", \"pts\": [" +
                        string.Join(", ", f.Pts.Select(q => "[" + n(q[0]) + ", " + n(q[1]) + "]")) + "]}" +
                        (j < p.Features.Count - 1 ? ",\n" : "\n"));
                }
                s.Append("    ]}" + (i < parts.Count - 1 ? ",\n" : "\n"));
            }
            s.Append("  ],\n  \"wires\": {\"pins_z\": [" + string.Join(", ", Enumerable.Range(1, 8).Select(k => n(c.PinZ(k)))) +
                "], \"d\": " + n(c.WireD) + ", \"drop_x\": " + n(c.Drop0 + c.DropL / 2) + ", \"groove_y\": " + n((c.GrooveD - c.CompRecess) / 2) + ", \"slot_bottom\": 0, \"comp_l\": " + n(c.CompL) + ", \"fan_l\": " + n(c.FanL) +
                ", \"ins_od\": " + n(c.InsOD) + ", \"comp_order\": [" + string.Join(", ", Cfg.CompOrder) + "]" +
                ", \"floor\": " + n(c.FloorTop) + ", \"tongue_x0\": " + n(c.TongueX0) + ", \"tongue_end\": " + n(c.TongueEnd) +
                ", \"tip_top\": " + n(c.TipTop - c.SeatD) + ", \"root_top\": " + n(c.BedTop) + ", \"set_x\": " + n(c.SetX0 + c.SetL / 2) + ", \"set_depth\": " + n(c.SetDepth - c.SeatD) + ", \"ramp_x\": " + n(c.RampX) + ", \"peak_x\": " + n(c.PeakX) + ", \"body_l\": " + n(c.BodyL) + ", \"well_floor\": " + n(c.WellFloor) + "}\n}\n");
            File.WriteAllText(path, s.ToString());
            Console.WriteLine("Wrote " + path);
        }
    }
}
