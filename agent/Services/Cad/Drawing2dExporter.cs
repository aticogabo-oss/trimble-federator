namespace TrimbleFederatorAgent.Services.Cad;

public sealed record Drawing2dResult(string DxfPath, int Views, int VisibleSegments, int HiddenSegments, IReadOnlyDictionary<string, string> LayerNames);

/// <summary>
/// Acomoda las vistas proyectadas en el dibujo como una lámina de vistas ortogonales:
/// la planta en sus coordenadas reales (X, Y), las elevaciones debajo con sus cotas Z reales
/// y las isométricas a la derecha.
/// </summary>
public static class Drawing2dExporter
{
    public static Drawing2dResult WriteDxf(
        MeshScene scene,
        IReadOnlyList<ProjectedView> views,
        (double X, double Y, double Z) basePt,
        string dxfPath,
        bool withLabels)
    {
        var b = scene.Bounds();
        // Caja de referencia de la planta en coordenadas reales
        double pMinX = b.MinX, pMaxX = b.MaxX, pMinY = b.MinY, pMaxY = b.MaxY;
        var plan = views.FirstOrDefault(v => v.View.Key == "planta" && !v.IsEmpty);
        if (plan != null)
        {
            pMinX = plan.MinU + basePt.X; pMaxX = plan.MaxU + basePt.X;
            pMinY = plan.MinV + basePt.Y; pMaxY = plan.MaxV + basePt.Y;
        }
        var size = Math.Max(pMaxX - pMinX, pMaxY - pMinY);
        var gap = Math.Max(size * 0.15, 1e-3);
        var textH = Math.Max(size * 0.015, 1e-3);

        // Las elevaciones comparten fila; su Z real se conserva (y = Z) y se bajan con un solo desplazamiento
        var elevations = views.Where(v => v.View.Key is "frontal" or "posterior" or "izquierda" or "derecha" && !v.IsEmpty).ToList();
        double elevShiftY = 0;
        if (elevations.Count > 0)
        {
            var maxV = elevations.Max(v => v.MaxV) + basePt.Z;
            elevShiftY = (pMinY - gap) - maxV;
        }

        int visible = 0, hidden = 0, placed = 0;
        using var dxf = new DxfR12Writer(dxfPath);
        var labelLayer = withLabels ? dxf.Layer("TFED ROTULOS", 7) : null;

        double rowRightX = pMaxX + gap; // siguiente posición libre en la fila de elevaciones (a la derecha de la frontal)
        double rowLeftX = pMinX - gap;
        double isoX = pMaxX + gap;

        foreach (var view in views)
        {
            if (view.IsEmpty) continue;
            double offX, offY;
            switch (view.View.Key)
            {
                case "planta":
                    offX = basePt.X; offY = basePt.Y;
                    break;
                case "frontal":
                    // u = X - baseX → misma X que la planta
                    offX = basePt.X; offY = basePt.Z + elevShiftY;
                    break;
                case "derecha":
                case "posterior":
                    offX = rowRightX - view.MinU; offY = basePt.Z + elevShiftY;
                    rowRightX += (view.MaxU - view.MinU) + gap;
                    break;
                case "izquierda":
                    offX = rowLeftX - view.MaxU; offY = basePt.Z + elevShiftY;
                    rowLeftX -= (view.MaxU - view.MinU) + gap;
                    break;
                default: // isométricas: a la derecha de la planta, alineadas arriba
                    offX = isoX - view.MinU; offY = pMaxY - view.MaxV;
                    isoX += (view.MaxU - view.MinU) + gap;
                    break;
            }

            foreach (var (model, paths) in view.ByModel.OrderBy(k => k.Key, StringComparer.OrdinalIgnoreCase))
            {
                var friendly = Solids3dExporter.LayerName(model);
                var color = ColorFor(friendly);
                if (paths.Visible.Count > 0)
                {
                    var layer = dxf.Layer(friendly, color);
                    foreach (var path in paths.Visible)
                    {
                        dxf.Polyline2D(layer, path.Select(p => (p.X + offX, p.Y + offY)).ToList());
                        visible += path.Count - 1;
                    }
                }
                if (paths.Hidden.Count > 0)
                {
                    var layer = dxf.Layer(friendly + " OCULTO", 8, hidden: true);
                    foreach (var path in paths.Hidden)
                    {
                        dxf.Polyline2D(layer, path.Select(p => (p.X + offX, p.Y + offY)).ToList());
                        hidden += path.Count - 1;
                    }
                }
            }

            if (labelLayer != null)
                dxf.Text(labelLayer, view.MinU + offX, view.MinV + offY - textH * 3, textH, view.View.Label);
            placed++;
        }

        dxf.Close();
        return new Drawing2dResult(dxfPath, placed, visible, hidden, dxf.LayerNames);
    }

    private static int ColorFor(string name)
    {
        // Color estable por modelo/disciplina
        int[] palette = [1, 3, 5, 6, 30, 4, 2, 140, 200, 40, 90, 170, 230];
        var h = 0;
        foreach (var c in name) h = (h * 31 + c) & 0x7fffffff;
        return palette[h % palette.Length];
    }
}
