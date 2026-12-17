using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;
using Autodesk.Navisworks.Api;
using Autodesk.Navisworks.Api.Plugins;
using ComApi = Autodesk.Navisworks.Api.Interop.ComApi;
using ComBridge = Autodesk.Navisworks.Api.ComApi.ComApiBridge;

namespace TFedNavisExtract
{
    /// <summary>
    /// Se ejecuta desde línea de comandos:
    ///   Roamer.exe -NoGui -AddPluginAssembly "...\TFedNavisExtract.dll" -OpenFile "modelo.nwd"
    ///              -ExecuteAddInPlugin "TFedExtract.GBTX" "C:\salida\modelo.tfmesh" -Exit
    /// Escribe la geometría triangulada de cada objeto (coordenadas de mundo, unidades del documento)
    /// en un archivo binario .tfmesh que el Agente convierte a DWG (3D Solid / Flatshot / Planta 2D).
    /// </summary>
    [Plugin("TFedExtract", "GBTX", DisplayName = "Trimble Federator - Extraer geometría",
        ToolTip = "Extrae la geometría del modelo para Trimble Federation Gabotoxic")]
    public class ExtractPlugin : AddInPlugin
    {
        public override int Execute(params string[] parameters)
        {
            var outPath = parameters != null && parameters.Length > 0 ? parameters[0] : null;
            if (string.IsNullOrWhiteSpace(outPath))
                outPath = Path.Combine(Path.GetTempPath(), "tfed_extract.tfmesh");

            try
            {
                if (File.Exists(outPath + ".done")) File.Delete(outPath + ".done");
                if (File.Exists(outPath + ".error")) File.Delete(outPath + ".error");

                var doc = Autodesk.Navisworks.Api.Application.ActiveDocument;
                if (doc == null || doc.IsClear)
                    throw new InvalidOperationException("Navisworks no tiene ningún modelo abierto.");

                var summary = Extractor.Run(doc, outPath);
                File.WriteAllText(outPath + ".done", summary, Encoding.UTF8);
                return 0;
            }
            catch (Exception ex)
            {
                try { File.WriteAllText(outPath + ".error", ex.ToString(), Encoding.UTF8); } catch { }
                return 1;
            }
        }
    }

    internal static class Extractor
    {
        private const string PartitionClass = "LcOaPartition";

        public static string Run(Document doc, string outPath)
        {
            var items = new List<ModelItem>();
            var seen = new HashSet<ModelItem>();
            foreach (Model model in doc.Models)
            {
                foreach (ModelItem it in model.RootItem.DescendantsAndSelf)
                {
                    if (it.HasGeometry && seen.Add(it))
                        items.Add(it);
                }
            }

            var progressPath = outPath + ".progress";
            WriteProgress(progressPath, 0, items.Count, "Calibrando unidades");

            var scale = CalibrateScale(items);
            var tmpPath = outPath + ".tmp";
            long totalTris = 0;
            int written = 0;
            int failed = 0;
            var partitionCache = new Dictionary<ModelItem, string>();

            using (var fs = new FileStream(tmpPath, FileMode.Create, FileAccess.Write, FileShare.None, 1 << 20))
            using (var bw = new BinaryWriter(fs, Encoding.UTF8))
            {
                bw.Write(Encoding.ASCII.GetBytes("TFM1"));
                bw.Write(1); // versión del formato
                bw.Write(doc.Units.ToString());
                bw.Write(scale);
                bw.Write(doc.FileName ?? string.Empty);

                for (int i = 0; i < items.Count; i++)
                {
                    var it = items[i];
                    if (i % 100 == 0)
                        WriteProgress(progressPath, i, items.Count, "Extrayendo geometría");

                    try
                    {
                        var raw = Collect(it);
                        if (raw.Count < 9)
                            continue;

                        if (Math.Abs(scale - 1.0) > 1e-12)
                        {
                            for (int k = 0; k < raw.Count; k++) raw[k] *= scale;
                        }

                        Weld(raw, out var verts, out var tris);
                        if (tris.Count < 3)
                            continue;

                        GetColor(it, out var r, out var g, out var b);

                        bw.Write((byte)1);
                        bw.Write(FindModelName(it, partitionCache));
                        bw.Write(ItemName(it));
                        bw.Write(r);
                        bw.Write(g);
                        bw.Write(b);
                        bw.Write(verts.Count / 3);
                        foreach (var v in verts) bw.Write(v);
                        bw.Write(tris.Count / 3);
                        foreach (var t in tris) bw.Write(t);

                        totalTris += tris.Count / 3;
                        written++;
                    }
                    catch
                    {
                        failed++;
                    }
                }

                bw.Write((byte)0);
            }

            if (File.Exists(outPath)) File.Delete(outPath);
            File.Move(tmpPath, outPath);
            WriteProgress(progressPath, items.Count, items.Count, "Terminado");

            return string.Format(CultureInfo.InvariantCulture,
                "items={0};written={1};failed={2};triangles={3};units={4};scale={5}",
                items.Count, written, failed, totalTris, doc.Units, scale);
        }

        private static void WriteProgress(string path, int done, int total, string stage)
        {
            try { File.WriteAllText(path, done + "/" + total + "|" + stage); } catch { }
        }

        // Compara la caja de la geometría COM con la caja de la API .NET para detectar
        // si las coordenadas COM vienen en otra unidad (p. ej. pies vs. metros).
        private static double CalibrateScale(List<ModelItem> items)
        {
            var ratios = new List<double>();
            foreach (var it in items)
            {
                if (ratios.Count >= 60) break;
                try
                {
                    var bb = it.BoundingBox();
                    if (bb == null || bb.IsEmpty) continue;
                    var netDiag = Diag(bb.Min.X, bb.Min.Y, bb.Min.Z, bb.Max.X, bb.Max.Y, bb.Max.Z);
                    if (netDiag <= 0) continue;

                    var raw = Collect(it);
                    if (raw.Count < 9) continue;
                    double minX = double.MaxValue, minY = double.MaxValue, minZ = double.MaxValue;
                    double maxX = double.MinValue, maxY = double.MinValue, maxZ = double.MinValue;
                    for (int k = 0; k < raw.Count; k += 3)
                    {
                        minX = Math.Min(minX, raw[k]); maxX = Math.Max(maxX, raw[k]);
                        minY = Math.Min(minY, raw[k + 1]); maxY = Math.Max(maxY, raw[k + 1]);
                        minZ = Math.Min(minZ, raw[k + 2]); maxZ = Math.Max(maxZ, raw[k + 2]);
                    }
                    var comDiag = Diag(minX, minY, minZ, maxX, maxY, maxZ);
                    if (comDiag <= 0) continue;
                    ratios.Add(netDiag / comDiag);
                }
                catch { }
            }

            if (ratios.Count == 0) return 1.0;
            ratios.Sort();
            var median = ratios[ratios.Count / 2];

            double[] known = { 1.0, 0.001, 1000.0, 0.01, 100.0, 0.3048, 1 / 0.3048, 0.0254, 1 / 0.0254,
                               304.8, 1 / 304.8, 25.4, 1 / 25.4, 12.0, 1 / 12.0, 10.0, 0.1 };
            foreach (var k in known)
            {
                if (Math.Abs(median / k - 1.0) < 0.02)
                    return k;
            }
            return Math.Abs(median - 1.0) < 0.05 ? 1.0 : median;
        }

        private static double Diag(double ax, double ay, double az, double bx, double by, double bz)
        {
            var dx = bx - ax; var dy = by - ay; var dz = bz - az;
            return Math.Sqrt(dx * dx + dy * dy + dz * dz);
        }

        private static List<double> Collect(ModelItem it)
        {
            var collector = new TriangleCollector();
            var path = ComBridge.ToInwOaPath(it);
            var pathData = ToIntArray(path.ArrayData);

            foreach (ComApi.InwOaFragment3 frag in path.Fragments())
            {
                // Con geometría instanciada, Fragments() devuelve también los de otras instancias.
                var fragData = ToIntArray(frag.path.ArrayData);
                if (!SameArray(fragData, pathData))
                    continue;

                var transform = (ComApi.InwLTransform3f3)frag.GetLocalToWorldMatrix();
                collector.SetMatrix(ToDoubleArray(transform.Matrix));
                frag.GenerateSimplePrimitives(ComApi.nwEVertexProperty.eNORMAL, collector);
            }

            return collector.Coords;
        }

        private static void Weld(List<double> raw, out List<double> verts, out List<int> tris)
        {
            double minX = double.MaxValue, minY = double.MaxValue, minZ = double.MaxValue;
            double maxX = double.MinValue, maxY = double.MinValue, maxZ = double.MinValue;
            for (int k = 0; k < raw.Count; k += 3)
            {
                minX = Math.Min(minX, raw[k]); maxX = Math.Max(maxX, raw[k]);
                minY = Math.Min(minY, raw[k + 1]); maxY = Math.Max(maxY, raw[k + 1]);
                minZ = Math.Min(minZ, raw[k + 2]); maxZ = Math.Max(maxZ, raw[k + 2]);
            }
            var diag = Diag(minX, minY, minZ, maxX, maxY, maxZ);
            var tol = Math.Max(diag * 1e-7, 1e-9);

            var map = new Dictionary<(long, long, long), int>();
            verts = new List<double>(raw.Count / 2);
            tris = new List<int>(raw.Count / 3);
            var idx = new int[3];

            for (int t = 0; t + 8 < raw.Count; t += 9)
            {
                for (int c = 0; c < 3; c++)
                {
                    var x = raw[t + c * 3];
                    var y = raw[t + c * 3 + 1];
                    var z = raw[t + c * 3 + 2];
                    var key = ((long)Math.Round((x - minX) / tol), (long)Math.Round((y - minY) / tol), (long)Math.Round((z - minZ) / tol));
                    if (!map.TryGetValue(key, out var vi))
                    {
                        vi = verts.Count / 3;
                        map[key] = vi;
                        verts.Add(x); verts.Add(y); verts.Add(z);
                    }
                    idx[c] = vi;
                }

                if (idx[0] == idx[1] || idx[1] == idx[2] || idx[0] == idx[2])
                    continue;

                tris.Add(idx[0]); tris.Add(idx[1]); tris.Add(idx[2]);
            }
        }

        private static string FindModelName(ModelItem it, Dictionary<ModelItem, string> cache)
        {
            // El nodo "archivo" más cercano (LcOaPartition) es el archivo original (NWC, RVT, IFC, DWG).
            var chain = new List<ModelItem>();
            string found = null;
            for (var cur = it; cur != null; cur = cur.Parent)
            {
                if (cache.TryGetValue(cur, out var cached)) { found = cached; break; }
                chain.Add(cur);
                if (string.Equals(cur.ClassName, PartitionClass, StringComparison.Ordinal) && !string.IsNullOrWhiteSpace(cur.DisplayName))
                {
                    found = cur.DisplayName;
                    break;
                }
            }

            if (found == null)
            {
                var top = chain.Count > 0 ? chain[chain.Count - 1] : it;
                found = string.IsNullOrWhiteSpace(top.DisplayName) ? "MODELO" : top.DisplayName;
            }

            foreach (var c in chain)
            {
                if (!c.HasGeometry) cache[c] = found;
            }
            return found;
        }

        private static string ItemName(ModelItem it)
        {
            for (var cur = it; cur != null; cur = cur.Parent)
            {
                if (!string.IsNullOrWhiteSpace(cur.DisplayName))
                    return cur.DisplayName;
            }
            return string.Empty;
        }

        private static void GetColor(ModelItem it, out byte r, out byte g, out byte b)
        {
            r = g = b = 200;
            try
            {
                var c = it.Geometry != null ? it.Geometry.ActiveColor : null;
                if (c == null) return;
                r = (byte)Math.Max(0, Math.Min(255, Math.Round(c.R * 255)));
                g = (byte)Math.Max(0, Math.Min(255, Math.Round(c.G * 255)));
                b = (byte)Math.Max(0, Math.Min(255, Math.Round(c.B * 255)));
            }
            catch { }
        }

        private static int[] ToIntArray(object o)
        {
            var arr = (Array)o;
            var result = new int[arr.Length];
            int i = 0;
            foreach (var v in arr) result[i++] = Convert.ToInt32(v, CultureInfo.InvariantCulture);
            return result;
        }

        private static double[] ToDoubleArray(object o)
        {
            var arr = (Array)o;
            var result = new double[arr.Length];
            int i = 0;
            foreach (var v in arr) result[i++] = Convert.ToDouble(v, CultureInfo.InvariantCulture);
            return result;
        }

        private static bool SameArray(int[] a, int[] b)
        {
            if (a.Length != b.Length) return false;
            for (int i = 0; i < a.Length; i++)
                if (a[i] != b[i]) return false;
            return true;
        }
    }

    internal class TriangleCollector : ComApi.InwSimplePrimitivesCB
    {
        private double[] _m = { 1, 0, 0, 0, 0, 1, 0, 0, 0, 0, 1, 0, 0, 0, 0, 1 };
        public List<double> Coords { get; } = new List<double>();

        public void SetMatrix(double[] m)
        {
            if (m != null && m.Length >= 16) _m = m;
        }

        public void Triangle(ComApi.InwSimpleVertex v1, ComApi.InwSimpleVertex v2, ComApi.InwSimpleVertex v3)
        {
            Read(v1.coord, out var x1, out var y1, out var z1);
            Read(v2.coord, out var x2, out var y2, out var z2);
            Read(v3.coord, out var x3, out var y3, out var z3);
            Transform(ref x1, ref y1, ref z1);
            Transform(ref x2, ref y2, ref z2);
            Transform(ref x3, ref y3, ref z3);

            // Orientación coherente: la normal geométrica debe apuntar como las normales de vértice.
            double nx = 0, ny = 0, nz = 0;
            AddNormal(v1, ref nx, ref ny, ref nz);
            AddNormal(v2, ref nx, ref ny, ref nz);
            AddNormal(v3, ref nx, ref ny, ref nz);

            var ux = x2 - x1; var uy = y2 - y1; var uz = z2 - z1;
            var wx = x3 - x1; var wy = y3 - y1; var wz = z3 - z1;
            var cx = uy * wz - uz * wy;
            var cy = uz * wx - ux * wz;
            var cz = ux * wy - uy * wx;

            if (cx * nx + cy * ny + cz * nz < 0)
            {
                Coords.Add(x1); Coords.Add(y1); Coords.Add(z1);
                Coords.Add(x3); Coords.Add(y3); Coords.Add(z3);
                Coords.Add(x2); Coords.Add(y2); Coords.Add(z2);
            }
            else
            {
                Coords.Add(x1); Coords.Add(y1); Coords.Add(z1);
                Coords.Add(x2); Coords.Add(y2); Coords.Add(z2);
                Coords.Add(x3); Coords.Add(y3); Coords.Add(z3);
            }
        }

        public void Line(ComApi.InwSimpleVertex v1, ComApi.InwSimpleVertex v2) { }
        public void Point(ComApi.InwSimpleVertex v1) { }
        public void SnapPoint(ComApi.InwSimpleVertex v1) { }

        private void Transform(ref double x, ref double y, ref double z)
        {
            var m = _m;
            var nx = m[0] * x + m[4] * y + m[8] * z + m[12];
            var ny = m[1] * x + m[5] * y + m[9] * z + m[13];
            var nz = m[2] * x + m[6] * y + m[10] * z + m[14];
            var w = m[3] * x + m[7] * y + m[11] * z + m[15];
            if (Math.Abs(w) > 1e-12 && Math.Abs(w - 1.0) > 1e-12)
            {
                nx /= w; ny /= w; nz /= w;
            }
            x = nx; y = ny; z = nz;
        }

        private void AddNormal(ComApi.InwSimpleVertex v, ref double nx, ref double ny, ref double nz)
        {
            try
            {
                var n = v.normal;
                if (n == null) return;
                Read(n, out var x, out var y, out var z);
                var m = _m;
                nx += m[0] * x + m[4] * y + m[8] * z;
                ny += m[1] * x + m[5] * y + m[9] * z;
                nz += m[2] * x + m[6] * y + m[10] * z;
            }
            catch { }
        }

        private static void Read(object o, out double x, out double y, out double z)
        {
            var arr = (Array)o;
            var lb = arr.GetLowerBound(0);
            x = Convert.ToDouble(arr.GetValue(lb), CultureInfo.InvariantCulture);
            y = Convert.ToDouble(arr.GetValue(lb + 1), CultureInfo.InvariantCulture);
            z = Convert.ToDouble(arr.GetValue(lb + 2), CultureInfo.InvariantCulture);
        }
    }
}
