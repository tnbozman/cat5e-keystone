// SwBuilder.cs - draws the parts from Design.Build in SOLIDWORKS. Windows only (KeystoneBuilder.csproj).
//
// SOLIDWORKS is only the renderer and file writer: every number comes from Design.cs. Patterns from
// PineTree's TreeBuilder.cs (docs/CAD-as-Code.md in that repo): attach to a running SOLIDWORKS, turn
// off inference and pop-ups, AddToDB, select sketches by name, check every save, close stale documents.
//
// New here: each feature is a slab centred on Z = Zc. For Zc = 0 it is sketched on the Front plane;
// otherwise on a reference plane offset from Front. Every extrude and cut is mid-plane, so its direction
// can't come out wrong. Each offset plane's position is read back and the plane is flipped if needed,
// and sketch points go through the sketch's ModelToSketchTransform, so plane orientation can't
// mislead the geometry either. Finally each part's bounding box is compared with the C# geometry.

#if SOLIDWORKS
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using SolidWorks.Interop.sldworks;
using SolidWorks.Interop.swconst;

namespace Keystone
{
    static class SwBuilder
    {
        const double MM = 0.001;

        public static int Run(Cfg cfg, List<PartDef> parts, string dir)
        {
            SldWorks app = ConnectToSolidWorks();
            if (app == null) { Console.WriteLine("Could not connect to SOLIDWORKS."); return 1; }

            var toggles = new[] {
                swUserPreferenceToggle_e.swInputDimValOnCreate, swUserPreferenceToggle_e.swSketchInference,
                swUserPreferenceToggle_e.swSketchAutomaticRelations, swUserPreferenceToggle_e.swAutoNormalToSketchMode };
            var was = toggles.ToDictionary(t => t, t => app.GetUserPreferenceToggle((int)t));
            foreach (var t in toggles) app.SetUserPreferenceToggle((int)t, false);
            app.CommandInProgress = true;
            CloseDocsIn(app, dir);
            var openBefore = new HashSet<string>(((object[])app.GetDocuments() ?? new object[0])
                .Cast<ModelDoc2>().Select(d => d.GetTitle()));
            bool built = false;
            try
            {
                var paths = new Dictionary<string, string>();
                foreach (var p in parts) paths[p.Name] = MakePart(app, p, dir);
                MakeAssembly(app, parts, paths, dir);
                built = true;
            }
            finally
            {
                try
                {
                    if (!built)
                        foreach (var t in ((object[])app.GetDocuments() ?? new object[0]).Cast<ModelDoc2>()
                                 .Where(d => !openBefore.Contains(d.GetTitle())).Select(d => d.GetTitle()).ToList())
                        {
                            Console.WriteLine("Closing " + t + " (left over from this failed run)");
                            app.CloseDoc(t);
                        }
                    app.CommandInProgress = false;
                    foreach (var t in toggles) app.SetUserPreferenceToggle((int)t, was[t]);
                }
                catch (Exception) { /* SOLIDWORKS already gone */ }
            }
            Console.WriteLine("Done. The STLs are in model position: in the slicer, lay the body on a side face and the lid flat.");
            return 0;
        }

        static string MakePart(SldWorks app, PartDef d, string dir)
        {
            string tpl = app.GetUserPreferenceStringValue((int)swUserPreferenceStringValue_e.swDefaultTemplatePart);
            app.NewDocument(tpl, 0, 0, 0);
            var m = (ModelDoc2)app.ActiveDoc;
            if (m == null) throw new Exception("Could not create a part. Set Tools > Options > Default Templates > Part.");
            Console.WriteLine("  " + d.Name + ": new part created");
            m.SketchManager.AddToDB = true;
            m.SketchManager.DisplayWhenAdded = false;
            var view = m.ActiveView as ModelView;
            if (view != null) view.EnableGraphicsUpdate = false;
            var mu = (MathUtility)app.GetMathUtility();
            var planes = new Dictionary<string, Feature>();

            for (int i = 0; i < d.Features.Count; i++)
            {
                Feature f0 = null;
                var f = d.Features[i];
                string tag = "  " + d.Name + ": " + (i + 1) + "/" + d.Features.Count + " " + f.Label;
                SelectPlaneAt(m, f.Zc, planes);
                m.SketchManager.InsertSketch(true);
                var skf = m.SketchManager.ActiveSketch as Feature;
                if (skf == null) throw new Exception(tag + ": could not open a sketch");
                string sk = skf.Name;
                Console.WriteLine(tag + " (" + sk + ", Z " + Cfg.F(f.Zc) + ", " + Cfg.F(f.Width) + " wide)");
                var toSketch = ((Sketch)m.SketchManager.ActiveSketch).ModelToSketchTransform;
                DrawLoop(m, mu, toSketch, f.Pts, f.Zc);
                CloseAndSelectSketch(m, sk);
                if (f.Cut)
                    f0 = m.FeatureManager.FeatureCut4(
                        true, false, false, (int)swEndConditions_e.swEndCondMidPlane, 0,
                        f.Width * MM, 0, false, false, false, false, 0, 0,
                        false, false, false, false, false, true, true, true, true, false,
                        0, 0, false, false);
                else
                    f0 = m.FeatureManager.FeatureExtrusion2(
                        true, false, false, (int)swEndConditions_e.swEndCondMidPlane, 0,
                        f.Width * MM, 0, false, false, false, false, 0, 0,
                        false, false, false, false, true, true, true, 0, 0, false);
                if (f0 == null) throw new Exception(tag + ": " + (f.Cut ? "cut" : "extrude") + " failed");
                f0.Name = f.Label.Replace(' ', '_') + "_" + (i + 1);
            }
            if (view != null) view.EnableGraphicsUpdate = true;

            var bodies = (object[])((PartDoc)m).GetBodies2((int)swBodyType_e.swSolidBody, true);
            if (bodies == null || bodies.Length != 1)
                Console.WriteLine("  WARNING: " + d.Name + " has " + (bodies == null ? 0 : bodies.Length) + " bodies, expected 1");

            // The C# geometry says where the part should be; stop if SOLIDWORKS built something else.
            double[] box = (double[])((PartDoc)m).GetPartBox(true);
            double[] want = Design.Bounds(d);
            for (int k = 0; k < 6; k++)
                if (Math.Abs(box[k] / MM - want[k]) > 0.05)
                    throw new Exception(d.Name + ": SOLIDWORKS bounding box " + string.Join(", ", box.Select(v => Cfg.F(v / MM))) +
                        " doesn't match the design " + string.Join(", ", want.Select(Cfg.F)));
            var mp = (MassProperty)m.Extension.CreateMassProperty();
            if (mp != null) Console.WriteLine("  " + d.Name + ": volume " + (mp.Volume * 1e6).ToString("0.000") + " cm3 (render_stl.py prints the same figure)");

            CustomPropertyManager cpm = m.Extension.CustomPropertyManager[""];
            foreach (var kv in d.Props)
                cpm.Add3(kv.Key, (int)swCustomInfoType_e.swCustomInfoText, kv.Value,
                         (int)swCustomPropertyAddOption_e.swCustomPropertyReplaceValue);

            string path = Path.Combine(dir, d.Name + ".SLDPRT");
            SaveDoc(m, path);
            ExportStl(app, m, Path.Combine(dir, d.Name + ".STL"));
            app.CloseDoc(m.GetTitle());
            return path;
        }

        // Select the Front plane (z = 0) or a plane parallel to it at z, making that plane the first time.
        static void SelectPlaneAt(ModelDoc2 m, double z, Dictionary<string, Feature> planes)
        {
            m.ClearSelection2(true);
            if (Math.Abs(z) < 1e-9) { SelectFront(m); return; }
            string key = Cfg.F(z);
            Feature pf;
            if (!planes.TryGetValue(key, out pf))
            {
                foreach (bool flip in new[] { false, true })
                {
                    m.ClearSelection2(true);
                    SelectFront(m);
                    int cons = (int)swRefPlaneReferenceConstraints_e.swRefPlaneReferenceConstraint_Distance;
                    if (flip) cons |= (int)swRefPlaneReferenceConstraints_e.swRefPlaneReferenceConstraint_OptionFlip;
                    if (m.FeatureManager.InsertRefPlane(cons, Math.Abs(z) * MM, 0, 0, 0, 0) == null)
                        throw new Exception("Could not make a plane at Z " + key);
                    pf = (Feature)m.FeatureByPositionReverse(0);
                    var rp = (RefPlane)pf.GetSpecificFeature2();
                    double got = ((double[])((MathTransform)rp.Transform).ArrayData)[11] / MM;
                    if (Math.Abs(got - z) < 1e-4) break;
                    Console.WriteLine("    plane came out at Z " + Cfg.F(got) + ", flipping");
                    m.EditUndo2(1);
                    pf = null;
                }
                if (pf == null) throw new Exception("Could not place a plane at Z " + key);
                pf.Name = "Z " + key;
                planes[key] = pf;
            }
            m.ClearSelection2(true);
            pf.Select2(false, 0);
        }

        // Points are model coordinates (x, y, zc); the sketch's own transform maps them onto the sketch.
        static void DrawLoop(ModelDoc2 m, MathUtility mu, MathTransform toSketch, List<double[]> pts, double zc)
        {
            var s = pts.Select(p =>
            {
                var mp = (MathPoint)mu.CreatePoint(new[] { p[0] * MM, p[1] * MM, zc * MM });
                return (double[])((MathPoint)mp.MultiplyTransform(toSketch)).ArrayData;
            }).ToList();
            for (int i = 0; i < s.Count; i++)
            {
                double[] a = s[i], b = s[(i + 1) % s.Count];
                m.SketchManager.CreateLine(a[0], a[1], 0, b[0], b[1], 0);
            }
        }

        static void MakeAssembly(SldWorks app, List<PartDef> parts, Dictionary<string, string> paths, string dir)
        {
            foreach (var d in parts)
            {
                int err = 0, warn = 0;
                var doc = app.OpenDoc6(paths[d.Name], (int)swDocumentTypes_e.swDocPART,
                    (int)swOpenDocOptions_e.swOpenDocOptions_Silent, "", ref err, ref warn);
                if (doc == null) throw new Exception("Could not open " + paths[d.Name] + " (error " + err + ")");
            }
            Console.WriteLine("Building assembly");
            string tpl = app.GetUserPreferenceStringValue((int)swUserPreferenceStringValue_e.swDefaultTemplateAssembly);
            var am = (ModelDoc2)app.NewDocument(tpl, 0, 0, 0);
            if (am == null) throw new Exception("Could not create an assembly. Set Tools > Options > Default Templates > Assembly.");
            var asm = (AssemblyDoc)am;
            var mu = (MathUtility)app.GetMathUtility();
            foreach (var d in parts)
            {
                // Parts are modelled in place: insert anywhere, then pin an identity transform.
                Component2 comp = asm.AddComponent5(paths[d.Name],
                    (int)swAddComponentConfigOptions_e.swAddComponentConfigOptions_CurrentSelectedConfig, "", false, "", 0, 0, 0);
                if (comp == null) throw new Exception("Could not insert " + d.Name);
                comp.Transform2 = (MathTransform)mu.CreateTransform(new double[] { 1, 0, 0, 0, 1, 0, 0, 0, 1, 0, 0, 0, 1, 0, 0, 0 });
                comp.Select4(false, null, false);
                asm.FixComponent();
                am.ClearSelection2(true);
            }
            am.EditRebuild3();
            am.ShowNamedView2("*Isometric", (int)swStandardViews_e.swIsometricView);
            am.ViewZoomtofit2();
            SaveDoc(am, Path.Combine(dir, "KEYSTONE.SLDASM"));
        }

        // ---- From PineTree's TreeBuilder.cs, unchanged in behaviour ----

        static SldWorks ConnectToSolidWorks()
        {
            if (Type.GetTypeFromProgID("SldWorks.Application") == null)
            { Console.WriteLine("SOLIDWORKS is not registered on this PC."); return null; }
            SldWorks app = null;
            bool told = false;
            for (int i = 0; i < 600 && app == null; i++)
            {
                try { app = (SldWorks)GetActiveObject("SldWorks.Application"); }
                catch (Exception)
                {
                    if (!told)
                    {
                        Console.WriteLine("No running SOLIDWORKS found. Start it from 3DEXPERIENCE and leave it open.");
                        Console.WriteLine("Run this from a terminal at the same elevation as SOLIDWORKS. Waiting...");
                        told = true;
                    }
                    System.Threading.Thread.Sleep(1000);
                }
            }
            if (app == null) return null;
            Console.Write("Attached to SOLIDWORKS, waiting for it to finish loading");
            for (int i = 0; i < 300; i++)
            {
                try { if (app.StartupProcessCompleted) break; } catch (Exception) { }
                System.Threading.Thread.Sleep(1000);
                Console.Write(".");
            }
            Console.WriteLine();
            app.Visible = true;
            return app;
        }

        // Marshal.GetActiveObject is gone from .NET 5 and later, so ask COM for the running object directly
        // (as home-lab-rack's RackBuilder does).
        [System.Runtime.InteropServices.DllImport("ole32.dll", CharSet = System.Runtime.InteropServices.CharSet.Unicode, PreserveSig = false)]
        static extern void CLSIDFromProgID(string progId, out Guid clsid);
        [System.Runtime.InteropServices.DllImport("oleaut32.dll", PreserveSig = false)]
        static extern void GetActiveObject(ref Guid clsid, IntPtr reserved,
            [System.Runtime.InteropServices.MarshalAs(System.Runtime.InteropServices.UnmanagedType.IUnknown)] out object obj);

        static object GetActiveObject(string progId)
        {
            Guid clsid;
            CLSIDFromProgID(progId, out clsid);
            object obj;
            GetActiveObject(ref clsid, IntPtr.Zero, out obj);   // throws COMException if it isn't running
            return obj;
        }

        static void CloseAndSelectSketch(ModelDoc2 m, string name)
        {
            m.SketchManager.InsertSketch(true);
            m.ClearSelection2(true);
            if (!m.Extension.SelectByID2(name, "SKETCH", 0, 0, 0, false, 0, null, 0))
                throw new Exception("Could not select " + name);
        }

        static void SelectFront(ModelDoc2 m)
        {
            foreach (string n in new[] { "Front Plane", "Front", "Plane1" })
                if (m.Extension.SelectByID2(n, "PLANE", 0, 0, 0, false, 0, null, 0)) return;
            Feature f = (Feature)m.FirstFeature();
            while (f != null)
            {
                if (f.GetTypeName2() == "RefPlane") { f.Select2(false, 0); return; }
                f = (Feature)f.GetNextFeature();
            }
            throw new Exception("No Front plane found");
        }

        static void ExportStl(SldWorks app, ModelDoc2 m, string path)
        {
            int units = (int)swUserPreferenceIntegerValue_e.swExportStlUnits, quality = (int)swUserPreferenceIntegerValue_e.swSTLQuality;
            var toggles = new[] { swUserPreferenceToggle_e.swSTLBinaryFormat, swUserPreferenceToggle_e.swSTLShowInfoOnSave,
                                  swUserPreferenceToggle_e.swSTLPreview, swUserPreferenceToggle_e.swSTLDontTranslateToPositive };
            int unitsWas = app.GetUserPreferenceIntegerValue(units), qualityWas = app.GetUserPreferenceIntegerValue(quality);
            var was = toggles.ToDictionary(t => t, t => app.GetUserPreferenceToggle((int)t));
            try
            {
                app.SetUserPreferenceIntegerValue(units, (int)swLengthUnit_e.swMM);
                app.SetUserPreferenceIntegerValue(quality, (int)swSTLQuality_e.swSTLQuality_Fine);
                app.SetUserPreferenceToggle((int)swUserPreferenceToggle_e.swSTLBinaryFormat, true);
                app.SetUserPreferenceToggle((int)swUserPreferenceToggle_e.swSTLShowInfoOnSave, false);
                app.SetUserPreferenceToggle((int)swUserPreferenceToggle_e.swSTLPreview, false);
                app.SetUserPreferenceToggle((int)swUserPreferenceToggle_e.swSTLDontTranslateToPositive, false);
                m.ClearSelection2(true);
                int err = 0, warn = 0;
                bool ok = m.Extension.SaveAs3(path, (int)swSaveAsVersion_e.swSaveAsCurrentVersion,
                    (int)swSaveAsOptions_e.swSaveAsOptions_Silent | (int)swSaveAsOptions_e.swSaveAsOptions_Copy,
                    null, null, ref err, ref warn);
                if (!ok || err != 0) throw new Exception("STL export failed for " + path + " (error " + err + ")");
                Console.WriteLine("Saved " + path);
            }
            finally
            {
                app.SetUserPreferenceIntegerValue(units, unitsWas);
                app.SetUserPreferenceIntegerValue(quality, qualityWas);
                foreach (var t in toggles) app.SetUserPreferenceToggle((int)t, was[t]);
            }
        }

        static void SaveDoc(ModelDoc2 m, string path)
        {
            int err = 0, warn = 0;
            bool ok = m.Extension.SaveAs3(path, (int)swSaveAsVersion_e.swSaveAsCurrentVersion,
                (int)swSaveAsOptions_e.swSaveAsOptions_Silent, null, null, ref err, ref warn);
            if (!ok || err != 0)
                throw new Exception(string.Format("Could not save {0} (error {1}, warnings {2}). Is it open elsewhere or read-only?", path, err, warn));
            Console.WriteLine("Saved " + path);
        }

        static void CloseDocsIn(SldWorks app, string dir)
        {
            string full = Path.GetFullPath(dir).TrimEnd('\\') + "\\";
            Func<List<ModelDoc2>> inDir = () => ((object[])app.GetDocuments() ?? new object[0]).Cast<ModelDoc2>()
                .Where(d => (d.GetPathName() ?? "").StartsWith(full, StringComparison.OrdinalIgnoreCase))
                .OrderBy(d => d.GetType() == (int)swDocumentTypes_e.swDocASSEMBLY ? 0 : 1).ToList();
            for (int pass = 0; pass < 3; pass++)
            {
                var docs = inDir();
                if (docs.Count == 0) break;
                foreach (var t in docs.Select(d => d.GetTitle()).ToList())
                {
                    Console.WriteLine("Closing open " + t);
                    app.CloseDoc(t);
                }
            }
            var locked = Directory.GetFiles(full, "*.SLD*").Concat(Directory.GetFiles(full, "*.STL")).Where(f =>
            {
                try { using (File.Open(f, FileMode.Open, FileAccess.ReadWrite, FileShare.None)) { } return false; }
                catch (IOException) { return true; }
            }).ToList();
            if (locked.Count > 0)
                throw new Exception("These files are locked, so they can't be rebuilt: " + string.Join(", ", locked.Select(Path.GetFileName)) +
                    ". Close them in SOLIDWORKS (or restart it), or use a different output folder.");
        }
    }
}
#endif
