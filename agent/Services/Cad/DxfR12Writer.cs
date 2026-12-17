using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;

namespace TrimbleFederatorAgent.Services.Cad;

/// <summary>
/// Escritor DXF R12 (AC1009) mínimo: capas, tipos de línea, POLYLINE polyface (3D),
/// POLYLINE 2D, LINE y TEXT. R12 es el formato DXF más simple que AutoCAD importa sin
/// necesidad de handles ni objetos; el Agente lo pasa luego a DWG con AutoCAD Core Console.
/// </summary>
public sealed class DxfR12Writer : IDisposable
{
    private static readonly CultureInfo Inv = CultureInfo.InvariantCulture;
    private readonly string _path;
    private readonly string _entitiesTmp;
    private readonly StreamWriter _ent;
    private readonly Dictionary<string, (int Color, string Ltype)> _layers = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, string> _layerByFriendly = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, string> _friendlyByLayer = new(StringComparer.OrdinalIgnoreCase);
    private bool _hiddenLtype;
    private bool _closed;

    public int EntityCount { get; private set; }

    public DxfR12Writer(string path)
    {
        _path = path;
        _entitiesTmp = path + ".entities.tmp";
        _ent = new StreamWriter(_entitiesTmp, false, new UTF8Encoding(false), 1 << 20) { NewLine = "\r\n" };
    }

    /// <summary>Nombre de capa R12 válido (A-Z, 0-9, _ - $; máx. 31). Devuelve el nombre DXF.</summary>
    public string Layer(string friendlyName, int color = 7, bool hidden = false)
    {
        if (_layerByFriendly.TryGetValue(friendlyName, out var existing))
            return existing;

        var baseName = Regex.Replace(RemoveAccents(friendlyName), @"[^A-Za-z0-9_\-$]", "_").Trim('_');
        if (string.IsNullOrEmpty(baseName)) baseName = "CAPA";
        if (baseName.Length > 28) baseName = baseName[..28];
        baseName = baseName.ToUpperInvariant();

        var name = baseName;
        int n = 1;
        while (_layers.ContainsKey(name))
        {
            var suffix = "_" + n++;
            name = (baseName.Length + suffix.Length > 31 ? baseName[..(31 - suffix.Length)] : baseName) + suffix;
        }

        if (hidden) _hiddenLtype = true;
        _layers[name] = (Math.Clamp(color, 1, 255), hidden ? "HIDDEN" : "CONTINUOUS");
        _layerByFriendly[friendlyName] = name;
        _friendlyByLayer[name] = friendlyName;
        return name;
    }

    /// <summary>Pares (nombre DXF, nombre legible) para renombrar las capas después en AutoCAD.</summary>
    public IReadOnlyDictionary<string, string> LayerNames => _friendlyByLayer;

    public void Polyface(string layer, int color, IReadOnlyList<double> verts, IReadOnlyList<int> tris)
    {
        int nv = verts.Count / 3, nf = tris.Count / 3;
        W(0, "POLYLINE"); W(8, layer); if (color > 0) W(62, color);
        W(66, 1); W(10, 0.0); W(20, 0.0); W(30, 0.0); W(70, 64); W(71, nv); W(72, nf);
        for (int i = 0; i < nv; i++)
        {
            W(0, "VERTEX"); W(8, layer);
            W(10, verts[i * 3]); W(20, verts[i * 3 + 1]); W(30, verts[i * 3 + 2]);
            W(70, 192);
        }
        for (int f = 0; f < nf; f++)
        {
            W(0, "VERTEX"); W(8, layer);
            W(10, 0.0); W(20, 0.0); W(30, 0.0);
            W(70, 128);
            W(71, tris[f * 3] + 1); W(72, tris[f * 3 + 1] + 1); W(73, tris[f * 3 + 2] + 1);
        }
        W(0, "SEQEND"); W(8, layer);
        EntityCount++;
    }

    public void Polyline2D(string layer, IReadOnlyList<(double X, double Y)> pts, bool closed = false)
    {
        if (pts.Count < 2) return;
        if (pts.Count == 2 && !closed)
        {
            Line(layer, pts[0].X, pts[0].Y, pts[1].X, pts[1].Y);
            return;
        }
        W(0, "POLYLINE"); W(8, layer); W(66, 1); W(10, 0.0); W(20, 0.0); W(30, 0.0); W(70, closed ? 1 : 0);
        foreach (var p in pts)
        {
            W(0, "VERTEX"); W(8, layer); W(10, p.X); W(20, p.Y); W(30, 0.0);
        }
        W(0, "SEQEND"); W(8, layer);
        EntityCount++;
    }

    public void Line(string layer, double x1, double y1, double x2, double y2)
    {
        W(0, "LINE"); W(8, layer);
        W(10, x1); W(20, y1); W(30, 0.0);
        W(11, x2); W(21, y2); W(31, 0.0);
        EntityCount++;
    }

    public void Text(string layer, double x, double y, double height, string text)
    {
        W(0, "TEXT"); W(8, layer);
        W(10, x); W(20, y); W(30, 0.0);
        W(40, height);
        W(1, RemoveAccents(text));
        EntityCount++;
    }

    public void Close()
    {
        if (_closed) return;
        _closed = true;
        _ent.Flush();
        _ent.Dispose();

        using (var outW = new StreamWriter(_path, false, new UTF8Encoding(false), 1 << 20) { NewLine = "\r\n" })
        {
            void O(int code, string value) { outW.WriteLine(code.ToString(Inv)); outW.WriteLine(value); }

            O(0, "SECTION"); O(2, "HEADER");
            O(9, "$ACADVER"); O(1, "AC1009");
            O(0, "ENDSEC");

            O(0, "SECTION"); O(2, "TABLES");

            O(0, "TABLE"); O(2, "LTYPE"); O(70, (_hiddenLtype ? 2 : 1).ToString(Inv));
            O(0, "LTYPE"); O(2, "CONTINUOUS"); O(70, "0"); O(3, "Solid line"); O(72, "65"); O(73, "0"); O(40, "0.0");
            if (_hiddenLtype)
            {
                O(0, "LTYPE"); O(2, "HIDDEN"); O(70, "0"); O(3, "Hidden __ __ __ __");
                O(72, "65"); O(73, "2"); O(40, "0.375"); O(49, "0.25"); O(49, "-0.125");
            }
            O(0, "ENDTAB");

            O(0, "TABLE"); O(2, "LAYER"); O(70, (_layers.Count + 1).ToString(Inv));
            O(0, "LAYER"); O(2, "0"); O(70, "0"); O(62, "7"); O(6, "CONTINUOUS");
            foreach (var (name, info) in _layers)
            {
                O(0, "LAYER"); O(2, name); O(70, "0"); O(62, info.Color.ToString(Inv)); O(6, info.Ltype);
            }
            O(0, "ENDTAB");
            O(0, "ENDSEC");

            O(0, "SECTION"); O(2, "ENTITIES");
            outW.Flush();
            using (var src = File.OpenRead(_entitiesTmp))
            {
                src.CopyTo(outW.BaseStream);
            }
            outW.BaseStream.Flush();
            O(0, "ENDSEC");
            O(0, "EOF");
        }

        try { File.Delete(_entitiesTmp); } catch { }
    }

    public void Dispose() => Close();

    private void W(int code, string value)
    {
        _ent.WriteLine(code.ToString(Inv));
        _ent.WriteLine(value);
    }

    private void W(int code, int value) => W(code, value.ToString(Inv));

    private void W(int code, double value) => W(code, value.ToString("0.0#########", Inv));

    public static string RemoveAccents(string s)
    {
        var norm = s.Normalize(NormalizationForm.FormD);
        var sb = new StringBuilder(norm.Length);
        foreach (var ch in norm)
        {
            var cat = CharUnicodeInfo.GetUnicodeCategory(ch);
            if (cat != UnicodeCategory.NonSpacingMark)
                sb.Append(ch <= 127 ? ch : '_');
        }
        return sb.ToString().Normalize(NormalizationForm.FormC);
    }

    /// <summary>Índice de color AutoCAD (ACI) más cercano a un RGB.</summary>
    public static int NearestAci(byte r, byte g, byte b)
    {
        int best = 7;
        double bestD = double.MaxValue;
        for (int i = 1; i <= 255; i++)
        {
            if (i == 7) continue;
            var (ar, ag, ab) = AciRgb(i);
            double dr = ar - r, dg = ag - g, db = ab - b;
            var d = dr * dr * 0.3 + dg * dg * 0.59 + db * db * 0.11;
            if (d < bestD) { bestD = d; best = i; }
        }
        return best;
    }

    public static (int R, int G, int B) AciRgb(int i)
    {
        switch (i)
        {
            case 1: return (255, 0, 0);
            case 2: return (255, 255, 0);
            case 3: return (0, 255, 0);
            case 4: return (0, 255, 255);
            case 5: return (0, 0, 255);
            case 6: return (255, 0, 255);
            case 7: return (255, 255, 255);
            case 8: return (128, 128, 128);
            case 9: return (192, 192, 192);
            case 250: return (51, 51, 51);
            case 251: return (91, 91, 91);
            case 252: return (132, 132, 132);
            case 253: return (173, 173, 173);
            case 254: return (214, 214, 214);
            case 255: return (255, 255, 255);
        }
        if (i < 10 || i > 249) return (255, 255, 255);

        var hue = (i / 10 - 1) * 15.0;
        var sub = i % 10;
        double[] values = [1.0, 0.65, 0.5, 0.3, 0.15];
        var val = values[sub / 2];
        var (hr, hg, hb) = HueRgb(hue);
        if (sub % 2 == 1)
        {
            hr = (hr + 1) / 2; hg = (hg + 1) / 2; hb = (hb + 1) / 2;
        }
        return ((int)(hr * val * 255), (int)(hg * val * 255), (int)(hb * val * 255));
    }

    private static (double, double, double) HueRgb(double h)
    {
        h = ((h % 360) + 360) % 360 / 60.0;
        var x = 1 - Math.Abs(h % 2 - 1);
        return (int)h switch
        {
            0 => (1, x, 0),
            1 => (x, 1, 0),
            2 => (0, 1, x),
            3 => (0, x, 1),
            4 => (x, 0, 1),
            _ => (1, 0, x)
        };
    }
}
