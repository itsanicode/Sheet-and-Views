using System;
using Autodesk.Revit.DB;

namespace RevitAreaBatch
{
    internal static class ViewportTitlePlacement
    {
        private const double Tolerance = 1e-6;

        internal static UV ReferencePosition(Viewport viewport, ViewSheet sheet)
        {
            using (var label = viewport.GetLabelOutline())
            {
                if (label.IsEmpty)
                    return null;
                var paper = sheet.Outline;
                return new UV(label.MinimumPoint.X - paper.Min.U, label.MinimumPoint.Y - paper.Min.V);
            }
        }

        internal static XYZ GetShift(Viewport viewport, ViewSheet sheet, UV referencePosition)
        {
            using (var label = viewport.GetLabelOutline())
            {
                if (label.IsEmpty)
                    return null;

                var paper = sheet.Outline;
                var min = label.MinimumPoint;
                var max = label.MaximumPoint;
                double width = max.X - min.X;
                double height = max.Y - min.Y;
                double lastX = paper.Max.U - width;
                double lastY = paper.Max.V - height;
                if (lastX < paper.Min.U - Tolerance || lastY < paper.Min.V - Tolerance)
                    throw new InvalidOperationException("Viewport title is larger than the sheet bounds.");

                double requestedX = referencePosition == null ? min.X : paper.Min.U + referencePosition.U;
                double requestedY = referencePosition == null ? min.Y : paper.Min.V + referencePosition.V;
                double x = Math.Max(paper.Min.U, Math.Min(requestedX, lastX));
                double y = Math.Max(paper.Min.V, Math.Min(requestedY, lastY));
                return new XYZ(x - min.X, y - min.Y, 0);
            }
        }

        internal static void Apply(Viewport viewport, ViewSheet sheet, UV referencePosition)
        {
            var shift = GetShift(viewport, sheet, referencePosition);
            if (shift == null || shift.GetLength() <= Tolerance)
                return;

            var document = viewport.Document;
            var originalOffset = viewport.LabelOffset;
            XYZ originalCorner = LabelCorner(viewport);
            var targetCorner = originalCorner + shift;
            viewport.LabelOffset = originalOffset + shift;
            document.Regenerate();
            if (!SamePosition(LabelCorner(viewport), targetCorner))
            {
                // Measure the offset axes when the viewport maps them differently from sheet X/Y.
                double step = UnitUtils.ConvertToInternalUnits(10, UnitTypeId.Millimeters);
                viewport.LabelOffset = originalOffset + step * XYZ.BasisX;
                document.Regenerate();
                var xAxis = (LabelCorner(viewport) - originalCorner) / step;
                viewport.LabelOffset = originalOffset + step * XYZ.BasisY;
                document.Regenerate();
                var yAxis = (LabelCorner(viewport) - originalCorner) / step;

                double determinant = xAxis.X * yAxis.Y - yAxis.X * xAxis.Y;
                if (Math.Abs(determinant) <= Tolerance)
                    throw new InvalidOperationException("Revit did not expose movable viewport title offsets.");

                double x = (shift.X * yAxis.Y - shift.Y * yAxis.X) / determinant;
                double y = (xAxis.X * shift.Y - xAxis.Y * shift.X) / determinant;
                viewport.LabelOffset = originalOffset + new XYZ(x, y, 0);
                document.Regenerate();
            }

            if (!SamePosition(LabelCorner(viewport), targetCorner) || GetShift(viewport, sheet, referencePosition)?.GetLength() > Tolerance)
                throw new InvalidOperationException("Revit did not retain the viewport title placement inside the sheet.");
        }

        private static XYZ LabelCorner(Viewport viewport)
        {
            using (var label = viewport.GetLabelOutline())
            {
                if (label.IsEmpty)
                    throw new InvalidOperationException("Revit could not locate the viewport title.");
                return label.MinimumPoint;
            }
        }

        private static bool SamePosition(XYZ a, XYZ b) =>
            Math.Abs(a.X - b.X) <= Tolerance && Math.Abs(a.Y - b.Y) <= Tolerance;
    }
}
