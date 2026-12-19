// Program.cs - entry point.
//
//   KeystoneBuilder.exe [outputFolder] [--preview] [--json file] [--<any Cfg field> value]
//
// Steps 1-3 (parameters, geometry, checks) are plain C#. With --preview, or in the cross-platform
// preview build (preview/KeystonePreview.csproj, no SOLIDWORKS define), it stops there and writes the
// feature list as JSON for tools/render_stl.py. The Windows build (KeystoneBuilder.csproj, SOLIDWORKS
// defined) then drives a running SOLIDWORKS to make the parts, the assembly and the STLs.

using System;
using System.IO;

namespace Keystone
{
    static class Program
    {
        [STAThread]
        static int Main(string[] args)
        {
            try
            {
                var cfg = new Cfg();
                string dir = cfg.Parse(args)
                    ?? Path.Combine(System.Environment.GetFolderPath(System.Environment.SpecialFolder.MyDocuments), "Keystone");
                cfg.Print();
                var parts = Design.Build(cfg);
                Design.PrintParts(cfg, parts);
                if (!Design.Check(cfg)) return 3;
#if SOLIDWORKS
                bool previewOnly = cfg.Preview;
#else
                bool previewOnly = true;
#endif
                if (cfg.Json != null || previewOnly)
                {
                    string json = cfg.Json ?? Path.Combine(dir, "features.json");
                    Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(json)));
                    Design.WriteJson(cfg, parts, json);
                }
                if (previewOnly) { Console.WriteLine("Preview only: nothing built in SOLIDWORKS."); return 0; }
#if SOLIDWORKS
                Directory.CreateDirectory(dir);
                return SwBuilder.Run(cfg, parts, dir);
#else
                return 0;
#endif
            }
            catch (ArgumentException ex)
            {
                Console.WriteLine("Bad parameters: " + ex.Message);
                return 3;
            }
            catch (Exception ex)
            {
                Console.WriteLine("FAILED: " + ex);
                return 2;
            }
        }
    }
}
