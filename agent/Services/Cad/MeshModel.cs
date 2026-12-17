using System.Text;

namespace TrimbleFederatorAgent.Services.Cad;

/// <summary>Un objeto del modelo federado: malla indexada en coordenadas de mundo.</summary>
public sealed class MeshItem
{
    public required string Model { get; init; }
    public required string Name { get; init; }
    public byte R { get; init; } = 200;
    public byte G { get; init; } = 200;
    public byte B { get; init; } = 200;
    public required double[] Vertices { get; init; } // x,y,z
    public required int[] Triangles { get; init; }   // i,j,k (orientación hacia afuera)

    public int VertexCount => Vertices.Length / 3;
    public int TriangleCount => Triangles.Length / 3;
}

public sealed class MeshScene
{
    public string Units { get; init; } = "Meters";
    public double ScaleApplied { get; init; } = 1.0;
    public string SourceFile { get; init; } = string.Empty;
    public List<MeshItem> Items { get; } = [];

    public (double MinX, double MinY, double MinZ, double MaxX, double MaxY, double MaxZ) Bounds()
    {
        double minX = double.MaxValue, minY = double.MaxValue, minZ = double.MaxValue;
        double maxX = double.MinValue, maxY = double.MinValue, maxZ = double.MinValue;
        foreach (var it in Items)
        {
            var v = it.Vertices;
            for (int i = 0; i < v.Length; i += 3)
            {
                if (v[i] < minX) minX = v[i];
                if (v[i] > maxX) maxX = v[i];
                if (v[i + 1] < minY) minY = v[i + 1];
                if (v[i + 1] > maxY) maxY = v[i + 1];
                if (v[i + 2] < minZ) minZ = v[i + 2];
                if (v[i + 2] > maxZ) maxZ = v[i + 2];
            }
        }
        if (minX > maxX) return (0, 0, 0, 0, 0, 0);
        return (minX, minY, minZ, maxX, maxY, maxZ);
    }

    /// <summary>Código INSUNITS de AutoCAD para las unidades del documento de Navisworks.</summary>
    public int InsUnits => Units.ToLowerInvariant() switch
    {
        "millimeters" => 4,
        "centimeters" => 5,
        "meters" => 6,
        "kilometers" => 7,
        "inches" => 1,
        "feet" => 2,
        "miles" => 3,
        "yards" => 10,
        "micrometers" => 13,
        _ => 0
    };

    public static MeshScene Read(string path)
    {
        using var fs = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read, 1 << 20);
        using var br = new BinaryReader(fs, Encoding.UTF8);

        var magic = Encoding.ASCII.GetString(br.ReadBytes(4));
        if (magic != "TFM1")
            throw new InvalidDataException("El archivo de geometría no tiene el formato esperado (TFM1).");

        var version = br.ReadInt32();
        if (version != 1)
            throw new InvalidDataException($"Versión de geometría no soportada: {version}.");

        var scene = new MeshScene
        {
            Units = br.ReadString(),
            ScaleApplied = br.ReadDouble(),
            SourceFile = br.ReadString()
        };

        while (fs.Position < fs.Length)
        {
            var tag = br.ReadByte();
            if (tag == 0) break;
            if (tag != 1) throw new InvalidDataException($"Registro inesperado en la geometría ({tag}).");

            var model = br.ReadString();
            var name = br.ReadString();
            var r = br.ReadByte();
            var g = br.ReadByte();
            var b = br.ReadByte();
            var nv = br.ReadInt32();
            var verts = new double[nv * 3];
            for (int i = 0; i < verts.Length; i++) verts[i] = br.ReadDouble();
            var nt = br.ReadInt32();
            var tris = new int[nt * 3];
            for (int i = 0; i < tris.Length; i++) tris[i] = br.ReadInt32();

            scene.Items.Add(new MeshItem
            {
                Model = model,
                Name = name,
                R = r,
                G = g,
                B = b,
                Vertices = verts,
                Triangles = tris
            });
        }

        return scene;
    }

    /// <summary>Escribe en el mismo formato que el plugin (sirve para pruebas y para la autoprueba).</summary>
    public void Write(string path)
    {
        using var fs = new FileStream(path, FileMode.Create, FileAccess.Write);
        using var bw = new BinaryWriter(fs, Encoding.UTF8);
        bw.Write(Encoding.ASCII.GetBytes("TFM1"));
        bw.Write(1);
        bw.Write(Units);
        bw.Write(ScaleApplied);
        bw.Write(SourceFile);
        foreach (var it in Items)
        {
            bw.Write((byte)1);
            bw.Write(it.Model);
            bw.Write(it.Name);
            bw.Write(it.R);
            bw.Write(it.G);
            bw.Write(it.B);
            bw.Write(it.VertexCount);
            foreach (var v in it.Vertices) bw.Write(v);
            bw.Write(it.TriangleCount);
            foreach (var t in it.Triangles) bw.Write(t);
        }
        bw.Write((byte)0);
    }
}
