using System;
using System.Collections.Generic;
using System.Linq;
using System.Windows.Interop;
using Autodesk.Revit.Attributes;
using Autodesk.Revit.DB;
using Autodesk.Revit.UI;
using Autodesk.Revit.UI.Selection;

namespace RevitAreaBatch
{
    [Transaction(TransactionMode.Manual)]
    public sealed class AlignGuideGrid : IExternalCommand
    {
        private const double PositionTolerance = 1e-6;
        private const double AxisTolerance = 1e-5;

        private sealed class ModelGrid
        {
            internal string Name;
            internal Line Curve;
            internal double Offset;
        }

        public Result Execute(ExternalCommandData data, ref string message, ElementSet elements)
        {
            const string title = "Align Viewports to Guide Grid";
            var ui = data.Application.ActiveUIDocument;
            if (ui?.ActiveView is not ViewSheet sheet || sheet.IsPlaceholder || ui.Document.IsReadOnly)
            {
                TaskDialog.Show(title, "Open an editable sheet to align its plan viewports.");
                return Result.Cancelled;
            }

            var document = ui.Document;
            try
            {
                var guides = new FilteredElementCollector(document).OfCategory(BuiltInCategory.OST_GuideGrid)
                    .WhereElementIsNotElementType().OrderBy(g => g.Name).ToList();
                var viewports = sheet.GetAllViewports().Select(document.GetElement).OfType<Viewport>()
                    .Where(v => document.GetElement(v.ViewId) is ViewPlan)
                    .Select(v => new GuideAlignWindow.ViewportItem { Viewport = v, Name = document.GetElement(v.ViewId).Name })
                    .OrderBy(v => v.Name).ToList();
                if (guides.Count == 0 || viewports.Count == 0)
                {
                    TaskDialog.Show(title, guides.Count == 0
                        ? "Create a guide grid in Revit first."
                        : "Place at least one plan viewport on this sheet first.");
                    return Result.Cancelled;
                }

                var window = new GuideAlignWindow(sheet, guides, viewports, ui.Selection.GetElementIds());
                new WindowInteropHelper(window) { Owner = data.Application.MainWindowHandle };
                if (window.ShowDialog() != true)
                    return Result.Cancelled;

                var targets = window.Targets.Select(viewport => (
                    Viewport: viewport,
                    Anchor: FindModelAnchor(document, viewport, window.Vertical, window.Horizontal))).ToList();

                using (var group = new TransactionGroup(document, title))
                {
                    if (group.Start() != TransactionStatus.Started)
                        throw new InvalidOperationException("Revit could not start the alignment.");
                    try
                    {
                        ApplyGuide(sheet, window.Guide);
                        var target = FindGuideAnchor(window.Guide, sheet);
                        if (target == null)
                        {
                            try
                            {
                                target = ui.Selection.PickPoint(ObjectSnapTypes.Intersections,
                                    $"Snap to the single intersection of guide grid '{window.Guide.Name}'.");
                            }
                            catch (Autodesk.Revit.Exceptions.InvalidOperationException)
                            {
                                throw new InvalidOperationException(
                                    "Revit could not read the guide intersection or start a point pick on this sheet.");
                            }
                        }

                        using (var transaction = new Transaction(document, "Move plan viewports"))
                        {
                            if (transaction.Start() != TransactionStatus.Started)
                                throw new InvalidOperationException("Revit could not start moving the viewports.");
                            foreach (var entry in targets)
                            {
                                var offset = new XYZ(target.X - entry.Anchor.X, target.Y - entry.Anchor.Y, 0);
                                if (offset.GetLength() > PositionTolerance)
                                    entry.Viewport.SetBoxCenter(entry.Viewport.GetBoxCenter() + offset);
                            }
                            document.Regenerate();
                            foreach (var entry in targets)
                            {
                                var actual = FindModelAnchor(document, entry.Viewport, window.Vertical, window.Horizontal);
                                if (Math.Abs(actual.X - target.X) > PositionTolerance ||
                                    Math.Abs(actual.Y - target.Y) > PositionTolerance)
                                    throw new InvalidOperationException("Revit did not place the model-grid intersection at the target point.");
                            }
                            if (transaction.Commit() != TransactionStatus.Committed)
                                throw new InvalidOperationException("Revit did not save the viewport moves.");
                        }
                        if (group.Assimilate() != TransactionStatus.Committed)
                            throw new InvalidOperationException("Revit did not save the alignment.");
                    }
                    finally
                    {
                        if (group.GetStatus() == TransactionStatus.Started)
                            group.RollBack();
                    }
                }

                TaskDialog.Show(title, $"Aligned {targets.Count} plan viewport(s) on {sheet.SheetNumber}.");
                return Result.Succeeded;
            }
            catch (Autodesk.Revit.Exceptions.OperationCanceledException)
            {
                return Result.Cancelled;
            }
            catch (Exception error)
            {
                TaskDialog.Show(title, error.Message);
                return Result.Cancelled;
            }
        }

        private static void ApplyGuide(ViewSheet sheet, Element guide)
        {
            var parameter = sheet.get_Parameter(BuiltInParameter.SHEET_GUIDE_GRID);
            if (parameter?.StorageType != StorageType.ElementId)
                throw new InvalidOperationException("Revit did not expose the Guide Grid setting on this sheet.");
            if (parameter.AsElementId() == guide.Id)
                return;
            if (parameter.IsReadOnly)
                throw new InvalidOperationException($"Assign '{guide.Name}' in the sheet's Guide Grid property and run Align again.");

            using (var transaction = new Transaction(sheet.Document, "Assign guide grid"))
            {
                if (transaction.Start() != TransactionStatus.Started || !parameter.Set(guide.Id) ||
                    transaction.Commit() != TransactionStatus.Committed)
                    throw new InvalidOperationException($"Revit could not assign the guide grid '{guide.Name}'.");
            }
        }

        private static XYZ FindGuideAnchor(Element guide, ViewSheet sheet)
        {
            List<Line> lines;
            using (var options = new Options { View = sheet })
            {
                try
                {
                    lines = GuideLines(guide.get_Geometry(options)).ToList();
                }
                catch (Autodesk.Revit.Exceptions.InvalidOperationException)
                {
                    return null;
                }
            }
            var vertical = lines.Where(line => Math.Abs(line.Direction.X) <= AxisTolerance);
            var horizontal = lines.Where(line => Math.Abs(line.Direction.Y) <= AxisTolerance);
            var points = new List<XYZ>();
            foreach (var x in vertical)
            foreach (var y in horizontal)
            {
                var point = Cross(x, y);
                if (point == null || !Interior(x, point) || !Interior(y, point))
                    continue;
                if (points.All(existing => existing.DistanceTo(point) > PositionTolerance))
                    points.Add(point);
            }
            return points.Count == 1 ? points[0] : null;
        }

        private static IEnumerable<Line> GuideLines(GeometryElement geometry)
        {
            if (geometry == null)
                yield break;
            foreach (var item in geometry)
            {
                if (item is Line line && line.IsBound)
                    yield return line;
                else if (item is GeometryInstance instance)
                    foreach (var nested in GuideLines(instance.GetInstanceGeometry()))
                        yield return nested;
            }
        }

        private static bool Interior(Line line, XYZ point)
        {
            var start = line.GetEndPoint(0);
            var end = line.GetEndPoint(1);
            double dx = end.X - start.X;
            double dy = end.Y - start.Y;
            double length = Math.Sqrt(dx * dx + dy * dy);
            if (length <= PositionTolerance)
                return false;
            double along = ((point.X - start.X) * dx + (point.Y - start.Y) * dy) / length;
            return along > PositionTolerance && along < length - PositionTolerance;
        }

        private static XYZ FindModelAnchor(Document document, Viewport viewport, string verticalName, string horizontalName)
        {
            var plan = (ViewPlan)document.GetElement(viewport.ViewId);
            if (viewport.Pinned)
                throw new InvalidOperationException($"Unpin the viewport for '{plan.Name}' before aligning it.");
            if (!plan.HasViewTransforms() || !viewport.HasViewportTransforms())
                throw new InvalidOperationException($"Revit did not provide sheet coordinates for '{plan.Name}'.");

            var regions = plan.GetModelToProjectionTransforms();
            if (regions.Count != 1)
                throw new InvalidOperationException($"'{plan.Name}' has a split crop. Alignment requires one crop region.");
            var region = regions[0];
            var boundary = region.GetBoundary();
            var polygon = boundary?.SelectMany(curve =>
            {
                var points = curve.Tessellate();
                return points.Take(points.Count - 1);
            }).ToList();
            var toSheet = viewport.GetProjectionToSheetTransform().Multiply(region.GetModelToProjectionTransform());
            var vertical = new List<ModelGrid>();
            var horizontal = new List<ModelGrid>();
            foreach (var grid in VisibleGrids(document, plan))
            {
                var direction = toSheet.OfVector(grid.Curve.Direction).Normalize();
                var start = toSheet.OfPoint(grid.Curve.GetEndPoint(0));
                if (Math.Abs(direction.X) <= AxisTolerance && Matches(verticalName, grid.Name))
                {
                    grid.Offset = start.X;
                    vertical.Add(grid);
                }
                else if (Math.Abs(direction.Y) <= AxisTolerance && Matches(horizontalName, grid.Name))
                {
                    grid.Offset = start.Y;
                    horizontal.Add(grid);
                }
            }
            if ((verticalName.Length > 0 && vertical.Count > 1) || (horizontalName.Length > 0 && horizontal.Count > 1))
                throw new InvalidOperationException($"'{plan.Name}' has more than one visible grid with a requested name.");

            foreach (var x in vertical.OrderBy(g => g.Offset))
            foreach (var y in horizontal.OrderByDescending(g => g.Offset))
            {
                var point = Cross(x.Curve, y.Curve);
                if (point != null && (polygon == null || Contains(polygon, point)))
                    return toSheet.OfPoint(point);
            }

            throw new InvalidOperationException($"No matching straight vertical and horizontal model grids cross inside '{plan.Name}'.");
        }

        private static IEnumerable<ModelGrid> VisibleGrids(Document document, ViewPlan plan)
        {
            using (var visible = new FilteredElementCollector(document, plan.Id))
            {
                foreach (var grid in visible.OfClass(typeof(Grid)).Cast<Grid>())
                    if (grid.Curve is Line line && line.IsBound)
                        yield return new ModelGrid { Name = grid.Name, Curve = line };
            }

            using (var links = new FilteredElementCollector(document, plan.Id))
            {
                foreach (var link in links.OfClass(typeof(RevitLinkInstance)).Cast<RevitLinkInstance>())
                {
                    if (link.GetLinkDocument() == null)
                        continue;
                    var transform = link.GetTotalTransform();
                    using (var visible = new FilteredElementCollector(document, plan.Id, link.Id))
                    {
                        foreach (var grid in visible.OfClass(typeof(Grid)).Cast<Grid>())
                            if (grid.Curve is Line line && line.IsBound)
                                yield return new ModelGrid { Name = grid.Name, Curve = (Line)line.CreateTransformed(transform) };
                    }
                }
            }
        }

        private static bool Matches(string requested, string actual) =>
            requested.Length == 0 || string.Equals(requested, actual, StringComparison.OrdinalIgnoreCase);

        private static XYZ Cross(Line first, Line second)
        {
            var a = first.GetEndPoint(0);
            var b = second.GetEndPoint(0);
            var d = first.Direction;
            var e = second.Direction;
            double determinant = d.X * e.Y - d.Y * e.X;
            if (Math.Abs(determinant) <= AxisTolerance)
                return null;
            double along = ((b.X - a.X) * e.Y - (b.Y - a.Y) * e.X) / determinant;
            return a + along * d;
        }

        private static bool Contains(IList<XYZ> polygon, XYZ point)
        {
            bool inside = false;
            for (int i = 0, j = polygon.Count - 1; i < polygon.Count; j = i++)
            {
                var a = polygon[j];
                var b = polygon[i];
                double dx = b.X - a.X;
                double dy = b.Y - a.Y;
                double cross = (point.X - a.X) * dy - (point.Y - a.Y) * dx;
                if (Math.Abs(cross) <= PositionTolerance * Math.Sqrt(dx * dx + dy * dy) &&
                    point.X >= Math.Min(a.X, b.X) - PositionTolerance && point.X <= Math.Max(a.X, b.X) + PositionTolerance &&
                    point.Y >= Math.Min(a.Y, b.Y) - PositionTolerance && point.Y <= Math.Max(a.Y, b.Y) + PositionTolerance)
                    return true;
                if ((a.Y > point.Y) != (b.Y > point.Y) && point.X < a.X + dx * (point.Y - a.Y) / dy)
                    inside = !inside;
            }
            return inside;
        }
    }
}
