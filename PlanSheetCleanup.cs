using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Linq;
using Autodesk.Revit.DB;

namespace RevitAreaBatch
{
    internal static class PlanSheetCleanup
    {
        private const double Tolerance = 1e-6;

        internal sealed class Item : INotifyPropertyChanged
        {
            private string status = "";
            internal Viewport Viewport { get; set; }
            internal ViewPlan Plan { get; set; }
            internal ViewSheet Sheet { get; set; }
            public string Label => $"{Sheet.SheetNumber} · {Plan.Name}";
            public event PropertyChangedEventHandler PropertyChanged;
            public string Status
            {
                get => status;
                internal set
                {
                    status = value;
                    PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(Status)));
                }
            }
        }

        internal sealed class Edit
        {
            internal Item Item { get; set; }
            internal bool Ready { get; set; }
            internal List<ElementId> Annotations { get; } = new List<ElementId>();
            internal List<(Grid Grid, Line Line)> Grids { get; } = new List<(Grid, Line)>();
        }

        private sealed class SheetCrop
        {
            internal Transform ToSheet;
            internal double Left;
            internal double Right;
            internal double Bottom;
            internal double Top;

            internal XYZ Anchor(bool center) => center
                ? new XYZ((Left + Right) / 2, (Bottom + Top) / 2, 0)
                : new XYZ(Left, Top, 0);
        }

        internal static XYZ CropAnchor(Item item, bool center) => ReadCrop(item).Anchor(center);

        private static SheetCrop ReadCrop(Item item)
        {
            var plan = item.Plan;
            if (!plan.CropBoxActive || !plan.HasViewTransforms() || !item.Viewport.HasViewportTransforms())
                throw new InvalidOperationException("An active plan crop and viewport transform are required.");

            var regions = plan.GetModelToProjectionTransforms();
            if (regions.Count != 1)
                throw new InvalidOperationException("Split crop regions are unsupported.");
            var boundary = regions[0].GetBoundary();
            if (boundary == null)
                throw new InvalidOperationException("The view has no accessible crop boundary.");

            var edges = boundary.OfType<Line>().ToList();
            if (boundary.Count() != 4 || edges.Count != 4)
                throw new InvalidOperationException("A single rectangular crop is required.");
            var toSheet = item.Viewport.GetProjectionToSheetTransform().Multiply(regions[0].GetModelToProjectionTransform());
            var points = edges.Select(edge => toSheet.OfPoint(edge.GetEndPoint(0))).ToList();
            foreach (var edge in edges)
            {
                var direction = toSheet.OfVector(edge.Direction).Normalize();
                if (Math.Min(Math.Abs(direction.X), Math.Abs(direction.Y)) > Tolerance)
                    throw new InvalidOperationException("The rectangular crop must align with the sheet axes.");
            }

            return new SheetCrop
            {
                ToSheet = toSheet,
                Left = points.Min(p => p.X),
                Right = points.Max(p => p.X),
                Bottom = points.Min(p => p.Y),
                Top = points.Max(p => p.Y)
            };
        }

        internal static Edit Preview(Item item, Item reference, XYZ referencePoint, double margin, bool center, bool hideAnnotations, bool fitTitles, UV referenceTitle)
        {
            var edit = new Edit { Item = item };
            try
            {
                if (item.Viewport.Pinned)
                    throw new InvalidOperationException("Viewport is pinned.");
                if (item.Plan.Scale != reference.Plan.Scale)
                    throw new InvalidOperationException("Plan scale differs from the reference.");
                if (item.Viewport.Rotation != reference.Viewport.Rotation)
                    throw new InvalidOperationException("Viewport rotation differs from the reference.");

                var crop = ReadCrop(item);
                int skipped = 0;
                var document = item.Plan.Document;
                using (var collector = new FilteredElementCollector(document, item.Plan.Id))
                {
                    foreach (var grid in collector.OfClass(typeof(Grid)).Cast<Grid>())
                    {
                        if (grid.GetDatumExtentTypeInView(DatumEnds.End0, item.Plan) != DatumExtentType.ViewSpecific ||
                            grid.GetDatumExtentTypeInView(DatumEnds.End1, item.Plan) != DatumExtentType.ViewSpecific)
                        {
                            skipped++;
                            continue;
                        }

                        var curves = grid.GetCurvesInView(DatumExtentType.ViewSpecific, item.Plan);
                        if (curves.Count != 1 || curves[0] is not Line line || !line.IsBound)
                        {
                            skipped++;
                            continue;
                        }

                        var trimmed = Shorten(line, crop, margin, document.Application.ShortCurveTolerance);
                        if (trimmed != null && grid.IsCurveValidInView(DatumExtentType.ViewSpecific, item.Plan, trimmed))
                            edit.Grids.Add((grid, trimmed));
                        else if (trimmed != null)
                            skipped++;
                    }
                }

                if (hideAnnotations)
                    edit.Annotations.AddRange(ExteriorAnnotations(item.Plan, crop));
                bool move = crop.Anchor(center).DistanceTo(referencePoint) > Tolerance;
                var titleShift = fitTitles ? ViewportTitlePlacement.GetShift(item.Viewport, item.Sheet, referenceTitle) : null;
                bool moveTitle = titleShift?.GetLength() > Tolerance;
                edit.Ready = edit.Grids.Count > 0 || edit.Annotations.Count > 0 || move || moveTitle;
                string result = edit.Ready ? $"{edit.Grids.Count} grids to shorten · {(move ? "move viewport" : "already aligned")}"
                    : "Already fits and aligns";
                if (fitTitles)
                    result += titleShift == null ? " · no visible title"
                        : moveTitle || move || edit.Grids.Count > 0 || edit.Annotations.Count > 0 ? " · fit title" : " · title fits";
                if (hideAnnotations)
                    result += $" · {edit.Annotations.Count} annotations to hide";
                item.Status = skipped == 0 ? result : $"{result} · {skipped} grids skipped";
            }
            catch (Exception error)
            {
                item.Status = error.Message;
            }
            return edit;
        }

        private static IEnumerable<ElementId> ExteriorAnnotations(ViewPlan plan, SheetCrop crop)
        {
            var owners = new List<ElementId> { plan.Id };
            ElementId parent = plan.GetPrimaryViewId();
            if (parent != ElementId.InvalidElementId)
                owners.Add(parent);

            foreach (var owner in owners)
            {
                var ownerView = plan.Document.GetElement(owner) as View;
                using (var collector = new FilteredElementCollector(plan.Document))
                {
                    foreach (var annotation in collector.OwnedByView(owner).WhereElementIsNotElementType())
                    {
                        if (annotation.Category?.CategoryType != CategoryType.Annotation ||
                            !annotation.ViewSpecific || annotation is DatumPlane || annotation is View ||
                            !annotation.CanBeHidden(plan) || annotation.IsHidden(plan) ||
                            plan.GetCategoryHidden(annotation.Category.Id))
                            continue;

                        var bounds = annotation.get_BoundingBox(plan);
                        if (bounds == null && ownerView != null && owner != plan.Id)
                            bounds = annotation.get_BoundingBox(ownerView);
                        if (bounds != null && IsOutside(bounds, crop))
                            yield return annotation.Id;
                    }
                }
            }
        }

        private static bool IsOutside(BoundingBoxXYZ bounds, SheetCrop crop)
        {
            var toSheet = crop.ToSheet.Multiply(bounds.Transform);
            var corners = from x in new[] { bounds.Min.X, bounds.Max.X }
                          from y in new[] { bounds.Min.Y, bounds.Max.Y }
                          from z in new[] { bounds.Min.Z, bounds.Max.Z }
                          select toSheet.OfPoint(new XYZ(x, y, z));
            var points = corners.ToList();
            return points.All(p => p.X < crop.Left - Tolerance) ||
                   points.All(p => p.X > crop.Right + Tolerance) ||
                   points.All(p => p.Y < crop.Bottom - Tolerance) ||
                   points.All(p => p.Y > crop.Top + Tolerance);
        }

        private static void HideOnlyInTarget(Edit edit)
        {
            var plan = edit.Item.Plan;
            var document = plan.Document;
            var parentId = plan.GetPrimaryViewId();
            var parent = parentId == ElementId.InvalidElementId ? plan : document.GetElement(parentId) as ViewPlan ?? plan;
            var related = parent.GetDependentViewIds().Append(parent.Id)
                .Where(id => id != plan.Id).Select(id => document.GetElement(id) as View)
                .Where(view => view != null).ToList();
            var elements = edit.Annotations.Select(document.GetElement).ToList();
            var previouslyHidden = related.SelectMany(view =>
                elements.Select(element => (View: view, Element: element, Hidden: element.IsHidden(view)))).ToList();

            plan.HideElements(edit.Annotations);
            document.Regenerate();
            if (elements.Any(element => !element.IsHidden(plan)) ||
                previouslyHidden.Any(state => state.Element.IsHidden(state.View) != state.Hidden))
                throw new InvalidOperationException("Revit could not hide these annotations in this view alone.");
        }

        private static Line Shorten(Line line, SheetCrop crop, double margin, double minLength)
        {
            var start = line.GetEndPoint(0);
            var end = line.GetEndPoint(1);
            var a = crop.ToSheet.OfPoint(start);
            var b = crop.ToSheet.OfPoint(end);
            var direction = b - a;
            double paperLength = Math.Sqrt(direction.X * direction.X + direction.Y * direction.Y);
            if (paperLength <= Tolerance)
                return null;

            double low = 0;
            double high = 1;
            if (!Clip(a.X, direction.X, crop.Left, crop.Right, ref low, ref high) ||
                !Clip(a.Y, direction.Y, crop.Bottom, crop.Top, ref low, ref high))
                return null;

            double padding = margin / paperLength;
            low = Math.Max(0, low - padding);
            high = Math.Min(1, high + padding);
            if ((high - low) * line.Length <= minLength ||
                (low * paperLength <= Tolerance && (1 - high) * paperLength <= Tolerance))
                return null;
            var interval = end - start;
            return Line.CreateBound(start + low * interval, start + high * interval);
        }

        private static bool Clip(double origin, double delta, double min, double max, ref double low, ref double high)
        {
            if (Math.Abs(delta) <= Tolerance)
                return origin >= min - Tolerance && origin <= max + Tolerance;
            double a = (min - origin) / delta;
            double b = (max - origin) / delta;
            low = Math.Max(low, Math.Min(a, b));
            high = Math.Min(high, Math.Max(a, b));
            return low <= high;
        }

        internal static int Apply(Document document, List<Edit> edits, XYZ referencePoint, bool center,
            bool fitTitles, UV referenceTitle)
        {
            using (var transaction = new Transaction(document, "Clean Up Plan Sheets"))
            {
                if (transaction.Start() != TransactionStatus.Started)
                    throw new InvalidOperationException("Revit could not start the update.");
                string context = "";
                try
                {
                    foreach (var edit in edits)
                    foreach (var grid in edit.Grids)
                    {
                        context = $"{edit.Item.Label}, grid {grid.Grid.Name}. ";
                        grid.Grid.SetCurveInView(DatumExtentType.ViewSpecific, edit.Item.Plan, grid.Line);
                    }

                    foreach (var edit in edits.Where(item => item.Annotations.Count > 0))
                    {
                        context = edit.Item.Label + ". ";
                        HideOnlyInTarget(edit);
                    }

                    document.Regenerate();
                    foreach (var edit in edits)
                    {
                        context = edit.Item.Label + ". ";
                        var offset = referencePoint - CropAnchor(edit.Item, center);
                        if (offset.GetLength() > Tolerance)
                            edit.Item.Viewport.SetBoxCenter(edit.Item.Viewport.GetBoxCenter() + offset);
                    }

                    document.Regenerate();
                    if (fitTitles)
                    {
                        foreach (var edit in edits)
                        {
                            context = edit.Item.Label + ", viewport title. ";
                            ViewportTitlePlacement.Apply(edit.Item.Viewport, edit.Item.Sheet, referenceTitle);
                        }
                    }
                    foreach (var edit in edits)
                    {
                        context = edit.Item.Label + ". ";
                        if (CropAnchor(edit.Item, center).DistanceTo(referencePoint) > Tolerance)
                            throw new InvalidOperationException("Revit did not retain the requested crop alignment.");
                    }

                    context = "";
                    if (transaction.Commit() != TransactionStatus.Committed)
                        throw new InvalidOperationException("Revit did not save the sheet cleanup.");
                }
                catch (Exception error)
                {
                    if (transaction.GetStatus() == TransactionStatus.Started)
                        transaction.RollBack();
                    throw new InvalidOperationException(context + error.Message, error);
                }
            }
            return edits.Count;
        }
    }
}
