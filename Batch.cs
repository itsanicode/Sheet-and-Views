using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.RegularExpressions;
using Autodesk.Revit.DB;

namespace RevitAreaBatch
{
    internal enum Operation { CreateViews, CreateSheets, PlaceViews, RenameViews, RenameSheets, SyncPlanTitles }

    internal sealed class ScopeChoice
    {
        public ElementId Id { get; set; }
        public string Label { get; set; }
        internal string Name { get; set; }
    }

    internal sealed class BatchRow
    {
        public string Area { get; set; }
        public string Existing { get; set; }
        public string ViewName { get; set; }
        public string SheetNumber { get; set; }
        public string SheetName { get; set; }
        public ElementId ScopeId { get; set; }
        public string Status { get; set; }
        internal string ScopePattern { get; set; }
        internal ElementId SourceId { get; set; }
        internal ElementId TargetSheetId { get; set; }
        internal bool KeepSheetName { get; set; }
        internal View View { get; set; }
        internal ViewSheet Sheet { get; set; }
        internal bool AlreadyPlaced { get; set; }
        internal bool NeedsTitleUpdate { get; set; }
    }

    internal static class Naming
    {
        internal const int MaxBatchSize = 250;
        private static readonly Regex Token = new Regex(@"\{([^{}]+)\}");

        internal static List<string> ParseAreas(string text)
        {
            var areas = new List<string>();
            foreach (string part in Regex.Split(text.Trim(), @"[,;\s]+").Where(s => s.Length > 0))
            {
                var range = Regex.Match(part, @"^([A-Za-z])-([A-Za-z])$");
                if (!range.Success)
                {
                    if (!Regex.IsMatch(part, @"^[A-Za-z0-9_]+$"))
                        throw new ArgumentException($"Area '{part}' is invalid. Use A-N or a list such as A, B, NORTH.");
                    areas.Add(part);
                    continue;
                }

                char start = char.ToUpperInvariant(range.Groups[1].Value[0]);
                char end = char.ToUpperInvariant(range.Groups[2].Value[0]);
                if (start > end)
                    throw new ArgumentException($"Area range '{part}' must be ascending.");
                for (char area = start; area <= end; area++)
                    areas.Add(area.ToString());
            }

            if (areas.Count == 0 || areas.Count > MaxBatchSize)
                throw new ArgumentException($"Enter between 1 and {MaxBatchSize} areas.");
            if (areas.Distinct(StringComparer.OrdinalIgnoreCase).Count() != areas.Count)
                throw new ArgumentException("Each area must appear only once.");
            return areas;
        }

        internal static string Expand(string pattern, Dictionary<string, string> values)
        {
            string remainder = Token.Replace(pattern, "");
            if (remainder.Contains("{") || remainder.Contains("}"))
                throw new ArgumentException($"Unmatched braces in '{pattern}'.");
            return Token.Replace(pattern, match =>
            {
                string key = match.Groups[1].Value;
                if (!values.TryGetValue(key, out string value) || string.IsNullOrWhiteSpace(value))
                    throw new ArgumentException($"No value for {{{key}}} in '{pattern}'. Select a source or edit the pattern.");
                return value;
            }).Trim();
        }
    }

    internal sealed class Batch
    {
        private readonly Document document;
        internal List<ViewPlan> Plans { get; }
        internal List<ViewSheet> Sheets { get; }
        internal IEnumerable<View> RenamableViews => allViews.Where(v => !(v is ViewSheet) && !v.IsTemplate && v.CanBePrinted);
        internal List<ScopeChoice> Scopes { get; }
        private readonly List<View> allViews;
        private readonly ILookup<string, ViewPlan> plansByName;
        private readonly ILookup<string, ViewSheet> sheetsByNumber;

        internal Batch(Document document)
        {
            this.document = document;
            allViews = new FilteredElementCollector(document).OfClass(typeof(View)).Cast<View>().ToList();
            Plans = allViews.OfType<ViewPlan>().Where(v => !v.IsTemplate).OrderBy(v => v.Name).ToList();
            Sheets = allViews.OfType<ViewSheet>().OrderBy(s => s.SheetNumber).ToList();
            plansByName = Plans.ToLookup(p => p.Name, StringComparer.OrdinalIgnoreCase);
            sheetsByNumber = Sheets.ToLookup(s => s.SheetNumber, StringComparer.OrdinalIgnoreCase);
            Scopes = new FilteredElementCollector(document)
                .OfCategory(BuiltInCategory.OST_VolumeOfInterest).WhereElementIsNotElementType()
                .Select(e => new ScopeChoice { Id = e.Id, Label = e.Name, Name = e.Name }).OrderBy(e => e.Label).ToList();
            foreach (var group in Scopes.GroupBy(s => s.Label, StringComparer.OrdinalIgnoreCase).Where(g => g.Count() > 1))
                foreach (var scope in group)
                    scope.Label = $"{scope.Label} [ID {scope.Id.Value}]";
            Scopes.Insert(0, new ScopeChoice { Id = ElementId.InvalidElementId, Label = "Keep duplicated view setting" });
        }

        internal bool Validate(Operation operation, IList<BatchRow> rows, ViewPlan sourceView, ViewSheet sourceSheet,
            ViewDuplicateOption viewOption, SheetDuplicateOption sheetOption, bool useSheetCenter)
        {
            bool views = operation == Operation.CreateViews || operation == Operation.RenameViews;
            bool sheets = operation == Operation.CreateSheets || operation == Operation.RenameSheets;
            if (operation == Operation.RenameViews || operation == Operation.RenameSheets)
            {
                foreach (var row in rows)
                {
                    row.Existing = row.Existing?.Trim();
                    if (operation == Operation.RenameViews)
                        row.View = row.SourceId == null ? FindPlan(row.Existing) : document.GetElement(row.SourceId) as View;
                    else
                        row.Sheet = row.SourceId == null ? FindSheet(row.Existing) : document.GetElement(row.SourceId) as ViewSheet;
                }
            }
            var renamedViews = new HashSet<ElementId>(rows.Where(r => operation == Operation.RenameViews && r.View != null).Select(r => r.View.Id));
            var renamedSheets = new HashSet<ElementId>(rows.Where(r => operation == Operation.RenameSheets && r.Sheet != null).Select(r => r.Sheet.Id));
            var viewNames = new HashSet<string>(allViews.Where(v => !(v is ViewSheet) && !renamedViews.Contains(v.Id))
                .Select(v => v.Name), StringComparer.OrdinalIgnoreCase);
            var sheetNumbers = new HashSet<string>(Sheets.Where(s => !renamedSheets.Contains(s.Id))
                .Select(s => s.SheetNumber), StringComparer.OrdinalIgnoreCase);
            var placedViews = new Dictionary<ElementId, HashSet<ElementId>>();
            if (operation == Operation.PlaceViews)
            {
                foreach (var viewport in new FilteredElementCollector(document).OfClass(typeof(Viewport)).Cast<Viewport>())
                {
                    if (!placedViews.TryGetValue(viewport.ViewId, out var destinations))
                    {
                        destinations = new HashSet<ElementId>();
                        placedViews.Add(viewport.ViewId, destinations);
                    }
                    destinations.Add(viewport.SheetId);
                }
            }

            bool valid = true;
            foreach (var row in rows)
            {
                string issue = null;
                row.AlreadyPlaced = false;
                row.NeedsTitleUpdate = false;
                if (operation == Operation.PlaceViews)
                {
                    row.View = null;
                    row.Sheet = null;
                }
                row.ViewName = row.ViewName?.Trim();
                row.SheetName = row.SheetName?.Trim();
                row.SheetNumber = row.SheetNumber?.Trim();
                if ((views || operation == Operation.PlaceViews) && string.IsNullOrWhiteSpace(row.ViewName))
                    issue = "Enter a view name.";
                else if ((sheets || operation == Operation.PlaceViews) && string.IsNullOrWhiteSpace(row.SheetNumber))
                    issue = "Enter a sheet number.";
                else if (sheets && !row.KeepSheetName && string.IsNullOrWhiteSpace(row.SheetName))
                    issue = "Enter a sheet name.";
                else if (operation == Operation.CreateViews && row.ScopeId == null)
                    issue = $"Scope box '{row.ScopePattern}' not found or ambiguous. Select a box or keep the inherited setting.";
                else if (operation == Operation.CreateViews && !sourceView.CanViewBeDuplicated(viewOption))
                    issue = "Revit cannot duplicate the source view in this mode.";
                else if (operation == Operation.CreateSheets && !sourceSheet.CanBeDuplicated(sheetOption))
                    issue = "Revit cannot duplicate the source sheet in this mode.";
                else if (operation == Operation.RenameViews && row.View == null)
                    issue = "Existing view not found or ambiguous.";
                else if (operation == Operation.RenameSheets && (row.Sheet == null || row.Sheet.IsPlaceholder))
                    issue = "Existing project sheet not found or ambiguous.";
                else if (operation == Operation.RenameViews && !NamingUtils.IsValidName(row.ViewName))
                    issue = "The new view name contains characters Revit prohibits.";
                else if (views && !viewNames.Add(row.ViewName))
                    issue = "View name already in use.";
                else if (row.KeepSheetName && row.SheetNumber.IndexOfAny(new[] { '{', '}', '[', ']', '|', ';', '<', '>', '?', '`', '~' }) >= 0)
                    issue = "The new sheet number contains characters Revit prohibits.";
                else if (sheets && !sheetNumbers.Add(row.SheetNumber))
                    issue = "Sheet number already in use.";
                else if (operation == Operation.PlaceViews)
                {
                    row.View = row.SourceId == null ? FindPlan(row.ViewName) : document.GetElement(row.SourceId) as ViewPlan;
                    row.Sheet = row.TargetSheetId == null ? FindSheet(row.SheetNumber) : document.GetElement(row.TargetSheetId) as ViewSheet;
                    if (row.View == null)
                        issue = "Matching plan not found or ambiguous.";
                    else if (row.Sheet == null || row.Sheet.IsPlaceholder)
                        issue = "Matching project sheet not found or ambiguous.";
                    else if (placedViews.TryGetValue(row.View.Id, out var destinations) && destinations.Contains(row.Sheet.Id))
                        row.AlreadyPlaced = true;
                    else if (!useSheetCenter && row.Sheet.Id == sourceSheet?.Id)
                        issue = "Target is the reference sheet.";
                    else if (destinations != null)
                    {
                        string numbers = string.Join(", ", destinations
                            .Select(id => ((ViewSheet)document.GetElement(id)).SheetNumber).OrderBy(n => n));
                        issue = $"Plan is already on sheet {numbers}.";
                    }
                    else if (!Viewport.CanAddViewToSheet(document, row.Sheet.Id, row.View.Id))
                        issue = "Revit cannot place this plan on the target sheet.";
                }

                if (issue == null && row.View is ViewPlan &&
                    (operation == Operation.PlaceViews || operation == Operation.RenameViews))
                {
                    string title = operation == Operation.PlaceViews ? row.View.Name : row.ViewName;
                    var parameter = GetTitleOnSheet(row.View);
                    row.NeedsTitleUpdate = parameter?.AsString() != title;
                    if (row.NeedsTitleUpdate && (parameter == null || parameter.IsReadOnly))
                        issue = "Title on Sheet is locked or unavailable.";
                }

                string readyStatus = row.AlreadyPlaced
                    ? (row.NeedsTitleUpdate ? "Already placed · update title" : "Already placed · title matches")
                    : "Ready";
                row.Status = issue ?? readyStatus;
                valid &= issue == null;
            }

            if (operation == Operation.PlaceViews || operation == Operation.RenameViews)
                valid &= MarkRepeats(rows.Where(r => r.View != null), r => r.View.Id, "Plan appears more than once.");
            if (operation == Operation.RenameSheets || operation == Operation.PlaceViews)
                valid &= MarkRepeats(rows.Where(r => r.Sheet != null), r => r.Sheet.Id, "Sheet appears more than once.");
            return valid;
        }

        private static bool MarkRepeats(IEnumerable<BatchRow> rows, Func<BatchRow, ElementId> key, string message)
        {
            var repeats = rows.GroupBy(key).Where(g => g.Count() > 1).SelectMany(g => g).ToList();
            foreach (var row in repeats)
                row.Status = message;
            return repeats.Count == 0;
        }

        internal ViewPlan FindPlan(string key) => Unique(plansByName[key]);
        internal ViewSheet FindSheet(string key) => Unique(sheetsByNumber[key]);

        private static T Unique<T>(IEnumerable<T> items) where T : class
        {
            var matches = items.Take(2).ToList();
            return matches.Count == 1 ? matches[0] : null;
        }

        internal int Apply(Operation operation, IList<BatchRow> rows, ViewPlan sourceView, ViewSheet sourceSheet,
            ViewDuplicateOption viewOption, SheetDuplicateOption sheetOption, Viewport reference)
        {
            var changes = rows.Where(r => operation == Operation.SyncPlanTitles
                ? r.NeedsTitleUpdate : !r.AlreadyPlaced || r.NeedsTitleUpdate).ToList();
            if (changes.Count == 0)
                return 0;

            using (var transaction = new Transaction(document, "Area Batch – " + operation))
            {
                if (transaction.Start() != TransactionStatus.Started)
                    throw new InvalidOperationException("Revit could not start the batch.");
                var failures = new BatchFailures();
                transaction.SetFailureHandlingOptions(transaction.GetFailureHandlingOptions()
                    .SetFailuresPreprocessor(failures).SetClearAfterRollback(true));
                BatchRow current = null;
                var titleRows = new List<BatchRow>();
                try
                {
                    // Temporary names and numbers let selected rows exchange values.
                    if (operation == Operation.RenameViews || operation == Operation.RenameSheets)
                    {
                        foreach (var row in changes)
                        {
                            current = row;
                            string temporary = "AreaBatch-" + Guid.NewGuid().ToString("N");
                            if (operation == Operation.RenameViews)
                            {
                                if (row.View.Name != row.ViewName)
                                    row.View.Name = temporary;
                            }
                            else if (row.Sheet.SheetNumber != row.SheetNumber)
                                row.Sheet.SheetNumber = temporary;
                        }
                    }

                    foreach (var row in changes)
                    {
                        current = row;
                        switch (operation)
                        {
                            case Operation.CreateViews:
                                var plan = (ViewPlan)document.GetElement(sourceView.Duplicate(viewOption));
                                plan.Name = row.ViewName;
                                row.View = plan;
                                titleRows.Add(row);
                                if (row.ScopeId != null && row.ScopeId != ElementId.InvalidElementId)
                                    SetScope(plan, row.ScopeId);
                                break;
                            case Operation.CreateSheets:
                                var sheet = (ViewSheet)document.GetElement(sourceSheet.Duplicate(sheetOption));
                                sheet.Name = row.SheetName;
                                sheet.SheetNumber = row.SheetNumber;
                                break;
                            case Operation.PlaceViews:
                                if (!row.AlreadyPlaced)
                                    Place(row, reference);
                                titleRows.Add(row);
                                break;
                            case Operation.RenameViews:
                                if (row.View.Name != row.ViewName)
                                    row.View.Name = row.ViewName;
                                if (row.View is ViewPlan)
                                    titleRows.Add(row);
                                break;
                            case Operation.SyncPlanTitles:
                                titleRows.Add(row);
                                break;
                            case Operation.RenameSheets:
                                if (row.Sheet.SheetNumber != row.SheetNumber)
                                    row.Sheet.SheetNumber = row.SheetNumber;
                                if (!row.KeepSheetName && row.Sheet.Name != row.SheetName)
                                    row.Sheet.Name = row.SheetName;
                                break;
                        }
                    }
                    if (titleRows.Count > 0)
                    {
                        document.Regenerate();
                        foreach (var row in titleRows)
                        {
                            current = row;
                            MatchTitleToName(row.View);
                        }

                        document.Regenerate();
                        foreach (var row in titleRows)
                        {
                            current = row;
                            if (GetTitleOnSheet(row.View)?.AsString() != row.View.Name)
                                throw new InvalidOperationException($"Revit did not retain Title on Sheet for '{row.View.Name}'.");
                        }
                    }

                    current = null;
                    if (transaction.Commit() != TransactionStatus.Committed)
                        throw new InvalidOperationException(failures.Message ?? "Revit did not commit the changes.");
                }
                catch (Exception exception)
                {
                    if (transaction.GetStatus() == TransactionStatus.Started)
                        transaction.RollBack();
                    string item = current?.Area == null ? current?.Existing : $"Area {current.Area}";
                    string prefix = string.IsNullOrEmpty(item) ? "" : item + ". ";
                    throw new InvalidOperationException(prefix + exception.Message, exception);
                }
            }
            return changes.Count;
        }

        internal static Parameter GetTitleOnSheet(View view) =>
            view.get_Parameter(BuiltInParameter.VIEW_DESCRIPTION);

        private static void MatchTitleToName(View plan)
        {
            var parameter = GetTitleOnSheet(plan);
            if (parameter?.AsString() == plan.Name)
                return;
            if (parameter == null || parameter.IsReadOnly || !parameter.Set(plan.Name))
                throw new InvalidOperationException($"Could not set Title on Sheet for '{plan.Name}'.");
        }

        private static void SetScope(ViewPlan plan, ElementId scopeId)
        {
            var parameter = plan.get_Parameter(BuiltInParameter.VIEWER_VOLUME_OF_INTEREST_CROP);
            if (parameter?.AsElementId() == scopeId)
                return;
            if (parameter == null || parameter.IsReadOnly || !parameter.Set(scopeId))
                throw new InvalidOperationException($"Scope Box is locked or unavailable on '{plan.Name}'. Check its view template or leave the scope selection unchanged.");
        }

        private void Place(BatchRow row, Viewport reference)
        {
            if (!Viewport.CanAddViewToSheet(document, row.Sheet.Id, row.View.Id))
                throw new InvalidOperationException($"Revit cannot place '{row.View.Name}' on {row.Sheet.SheetNumber}.");

            if (reference == null)
            {
                var outline = row.Sheet.Outline;
                var center = new XYZ((outline.Min.U + outline.Max.U) / 2,
                                     (outline.Min.V + outline.Max.V) / 2, 0);
                Viewport.Create(document, row.Sheet.Id, row.View.Id, center);
                return;
            }

            XYZ referenceCenter = reference.GetBoxCenter();
            var viewport = Viewport.Create(document, row.Sheet.Id, row.View.Id, referenceCenter);
            if (viewport.GetTypeId() != reference.GetTypeId())
            {
                ElementId replacement = viewport.ChangeTypeId(reference.GetTypeId());
                if (replacement != ElementId.InvalidElementId)
                    viewport = (Viewport)document.GetElement(replacement);
            }
            viewport.Rotation = reference.Rotation;
            document.Regenerate();
            viewport.SetBoxCenter(referenceCenter);
        }

        private sealed class BatchFailures : IFailuresPreprocessor
        {
            internal string Message { get; private set; }

            public FailureProcessingResult PreprocessFailures(FailuresAccessor accessor)
            {
                var errors = accessor.GetFailureMessages()
                    .Where(failure => failure.GetSeverity() != FailureSeverity.Warning).ToList();
                if (errors.Count == 0)
                    return FailureProcessingResult.Continue;
                Message = string.Join(Environment.NewLine, errors.Select(f => f.GetDescriptionText()));
                return FailureProcessingResult.ProceedWithRollBack;
            }
        }
    }
}
