using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Linq;
using System.Text.RegularExpressions;
using Autodesk.Revit.DB;
using Autodesk.Revit.DB.ExtensibleStorage;

namespace RevitAreaBatch
{
    internal static class ScopeRegionGeometry
    {
        private static readonly Guid SchemaId = new Guid("b989ea99-2877-4e66-a75f-5c3f422e5606");
        private const string SourceField = "ScopeBoxUniqueId";
        private const double PositionTolerance = 1e-6;

        internal sealed class BoxRow : INotifyPropertyChanged
        {
            internal Element Element { get; }
            public string Name => Element.Name;
            private string text;
            private string status = "";

            internal BoxRow(Element element)
            {
                Element = element;
                string name = element.Name.Trim();
                text = Regex.IsMatch(name, "^[A-Za-z]$") ? "AREA " + name.ToUpperInvariant() : name;
            }

            public string Text
            {
                get => text;
                set
                {
                    if (text == value)
                        return;
                    text = value;
                    PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(Text)));
                }
            }

            public string Status
            {
                get => status;
                internal set
                {
                    if (status == value)
                        return;
                    status = value;
                    PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(Status)));
                }
            }

            public event PropertyChangedEventHandler PropertyChanged;
        }

        internal sealed class Footprint
        {
            internal BoxRow Row { get; set; }
            internal CurveLoop Boundary { get; set; }
            internal XYZ Center { get; set; }
        }

        internal static Footprint Read(BoxRow row, ViewPlan target)
        {
            double z = target.GenLevel.ProjectElevation;
            var projected = new List<XYZ>();
            using (var options = new Options { IncludeNonVisibleObjects = true })
            {
                foreach (var point in Vertices(row.Element.get_Geometry(options)))
                {
                    var xy = new XYZ(point.X, point.Y, z);
                    if (projected.All(existing => existing.DistanceTo(xy) > PositionTolerance))
                        projected.Add(xy);
                }
            }

            var corners = ConvexHull(projected);
            if (corners.Count != 4)
                throw new InvalidOperationException("Revit did not expose a rectangular footprint for this scope box.");

            var loop = new CurveLoop();
            for (int i = 0; i < corners.Count; i++)
            {
                var start = corners[i];
                var next = corners[(i + 1) % corners.Count];
                var direction = next - start;
                var following = corners[(i + 2) % corners.Count] - next;
                if (direction.GetLength() <= target.Document.Application.ShortCurveTolerance ||
                    Math.Abs(direction.Normalize().DotProduct(following.Normalize())) > PositionTolerance)
                    throw new InvalidOperationException("The projected scope box boundary is not rectangular.");
                loop.Append(Line.CreateBound(start, next));
            }

            return new Footprint
            {
                Row = row,
                Boundary = loop,
                Center = (corners[0] + corners[2]) / 2
            };
        }

        private static IEnumerable<XYZ> Vertices(GeometryElement geometry)
        {
            if (geometry == null)
                yield break;
            foreach (var item in geometry)
            {
                if (item is Line line && line.IsBound)
                {
                    yield return line.GetEndPoint(0);
                    yield return line.GetEndPoint(1);
                }
                else if (item is PolyLine polyline)
                {
                    foreach (var point in polyline.GetCoordinates())
                        yield return point;
                }
                else if (item is GeometryInstance instance)
                {
                    foreach (var point in Vertices(instance.GetInstanceGeometry()))
                        yield return point;
                }
                else if (item is Solid solid)
                {
                    foreach (Edge edge in solid.Edges)
                    {
                        var curve = edge.AsCurve();
                        if (curve is Line && curve.IsBound)
                        {
                            yield return curve.GetEndPoint(0);
                            yield return curve.GetEndPoint(1);
                        }
                    }
                }
            }
        }

        private static List<XYZ> ConvexHull(List<XYZ> points)
        {
            if (points.Count < 4)
                return points;
            var sorted = points.OrderBy(p => p.X).ThenBy(p => p.Y).ToList();
            var lower = HullSide(sorted);
            sorted.Reverse();
            var upper = HullSide(sorted);
            lower.RemoveAt(lower.Count - 1);
            upper.RemoveAt(upper.Count - 1);
            lower.AddRange(upper);
            return lower;
        }

        private static List<XYZ> HullSide(IEnumerable<XYZ> points)
        {
            var side = new List<XYZ>();
            foreach (var point in points)
            {
                while (side.Count >= 2)
                {
                    var edge = side[side.Count - 1] - side[side.Count - 2];
                    var next = point - side[side.Count - 1];
                    if (edge.X * next.Y - edge.Y * next.X > PositionTolerance * edge.GetLength())
                        break;
                    side.RemoveAt(side.Count - 1);
                }
                side.Add(point);
            }
            return side;
        }

        internal static HashSet<string> ExistingBoxes(ViewPlan target)
        {
            var ids = new HashSet<string>(StringComparer.Ordinal);
            var schema = Schema.Lookup(SchemaId);
            if (schema == null)
                return ids;

            using (var collector = new FilteredElementCollector(target.Document))
            {
                foreach (var element in collector.OwnedByView(target.Id).WherePasses(new ExtensibleStorageFilter(SchemaId)))
                {
                    var entity = element.GetEntity(schema);
                    if (entity.IsValid())
                        ids.Add(entity.Get<string>(schema.GetField(SourceField)));
                }
            }
            return ids;
        }

        internal static int Create(ViewPlan target, ElementId type, ElementId textType, List<Footprint> footprints)
        {
            var document = target.Document;
            var existing = ExistingBoxes(target);
            var schema = Schema.Lookup(SchemaId);
            if (schema == null)
            {
                var builder = new SchemaBuilder(SchemaId);
                builder.SetSchemaName("AreaBatchScopeBoxRegion");
                builder.AddSimpleField(SourceField, typeof(string));
                schema = builder.Finish();
            }
            var source = schema.GetField(SourceField);

            int count = 0;
            using (var transaction = new Transaction(document, "Scope Boxes to Filled Regions"))
            {
                if (transaction.Start() != TransactionStatus.Started)
                    throw new InvalidOperationException("Revit could not start creating filled regions.");
                string context = "";
                try
                {
                    foreach (var footprint in footprints)
                    {
                        var row = footprint.Row;
                        if (!existing.Add(row.Element.UniqueId))
                            continue;
                        context = row.Name + ". ";
                        var region = FilledRegion.Create(document, type, target.Id, new List<CurveLoop> { footprint.Boundary });
                        using (var options = new TextNoteOptions(textType)
                        {
                            HorizontalAlignment = HorizontalTextAlignment.Center,
                            VerticalAlignment = VerticalTextAlignment.Middle
                        })
                        {
                            var note = TextNote.Create(document, target.Id, footprint.Center, row.Text.Trim(), options);
                            var entity = new Entity(schema);
                            entity.Set(source, row.Element.UniqueId);
                            region.SetEntity(entity);
                            note.SetEntity(entity);
                        }
                        count++;
                    }
                    context = "";
                    if (transaction.Commit() != TransactionStatus.Committed)
                        throw new InvalidOperationException("Revit did not save the filled regions and labels.");
                }
                catch (Exception error)
                {
                    if (transaction.GetStatus() == TransactionStatus.Started)
                        transaction.RollBack();
                    throw new InvalidOperationException(context + error.Message, error);
                }
            }
            return count;
        }
    }
}
