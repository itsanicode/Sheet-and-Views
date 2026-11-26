using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.RegularExpressions;
using System.Windows;
using System.Windows.Interop;
using Autodesk.Revit.Attributes;
using Autodesk.Revit.DB;
using Autodesk.Revit.UI;

namespace RevitAreaBatch
{
    [Transaction(TransactionMode.Manual)]
    public sealed class OpenPlaceFromReference : IExternalCommand
    {
        public Result Execute(ExternalCommandData data, ref string message, ElementSet elements)
        {
            var active = data.Application.ActiveUIDocument;
            if (active?.ActiveView is not ViewSheet sheet || sheet.IsPlaceholder || active.Document.IsReadOnly)
            {
                TaskDialog.Show("Place Plans from Reference", "Open the editable sheet that contains your reference plan viewport.");
                return Result.Cancelled;
            }

            var window = new PlaceFromReferenceWindow(sheet, active.Selection.GetElementIds());
            if (window.ReferenceCount == 0)
            {
                TaskDialog.Show("Place Plans from Reference", "Place a plan on this sheet before using it as a reference.");
                return Result.Cancelled;
            }
            new WindowInteropHelper(window) { Owner = data.Application.MainWindowHandle };
            window.ShowDialog();
            return Result.Succeeded;
        }
    }

    public partial class PlaceFromReferenceWindow : Window
    {
        private static readonly Regex Separators = new Regex(@"[^\p{L}\p{Nd}]+");
        private readonly Batch batch;
        private readonly ViewSheet referenceSheet;
        private readonly List<Item<ViewPlan>> planItems;
        private readonly List<Item<ViewSheet>> sheetItems;
        private List<BatchRow> pending;

        private sealed class Item<T>
        {
            internal T Value { get; set; }
            public string Label { get; set; }
            internal string MatchName { get; set; }
        }

        internal PlaceFromReferenceWindow(ViewSheet sheet, ICollection<ElementId> selected)
        {
            InitializeComponent();
            referenceSheet = sheet;
            var document = sheet.Document;
            batch = new Batch(document);
            ReferenceSheetLabel.Text = "Reference sheet  ·  " + SheetLabel(sheet);
            var references = sheet.GetAllViewports()
                .Select(id => document.GetElement(id) as Viewport).Where(viewport => viewport != null)
                .Where(viewport => document.GetElement(viewport.ViewId) is ViewPlan)
                .Select(viewport => new Item<Viewport>
                {
                    Value = viewport,
                    Label = document.GetElement(viewport.ViewId).Name
                }).OrderBy(item => item.Label).ToList();
            ReferenceViewport.ItemsSource = references;
            ReferenceViewport.SelectedItem = references.FirstOrDefault(item => selected.Contains(item.Value.Id))
                ?? (references.Count == 1 ? references[0] : null);

            planItems = batch.Plans.Select(plan => new Item<ViewPlan>
            {
                Value = plan, Label = plan.Name, MatchName = Normalize(plan.Name)
            }).ToList();
            sheetItems = batch.Sheets.Where(target => !target.IsPlaceholder && target.Id != sheet.Id)
                .Select(target => new Item<ViewSheet>
                {
                    Value = target, Label = SheetLabel(target), MatchName = Normalize(target.Name)
                }).ToList();

            ReferenceViewport.SelectionChanged += (_, __) => InvalidatePreview();
            Plans.SelectionChanged += (_, __) => InvalidatePreview();
            Sheets.SelectionChanged += (_, __) => InvalidatePreview();
            PlanFilter.TextChanged += (_, __) => Plans.ItemsSource = Filter(planItems, PlanFilter.Text);
            SheetFilter.TextChanged += (_, __) => Sheets.ItemsSource = Filter(sheetItems, SheetFilter.Text);
            Plans.ItemsSource = planItems;
            Sheets.ItemsSource = sheetItems;
            InvalidatePreview();
        }

        internal int ReferenceCount => ReferenceViewport.Items.Count;
        private Viewport Reference => (ReferenceViewport.SelectedItem as Item<Viewport>)?.Value;

        private static string SheetLabel(ViewSheet sheet) => sheet.SheetNumber + " · " + sheet.Name;
        private static string Normalize(string text) => Separators.Replace(text, " ").Trim().ToUpperInvariant();

        private static List<Item<T>> Filter<T>(IEnumerable<Item<T>> items, string search) =>
            items.Where(item => item.Label.IndexOf(search.Trim(), StringComparison.OrdinalIgnoreCase) >= 0).ToList();

        private void InvalidatePreview()
        {
            pending = null;
            Results.ItemsSource = null;
            ApplyButton.IsEnabled = false;
            StatusText.Text = "Choose the reference viewport, target plans, and target sheets.";
        }

        private void PreviewClick(object sender, RoutedEventArgs args)
        {
            InvalidatePreview();
            var plans = Plans.SelectedItems.Cast<Item<ViewPlan>>().ToList();
            var sheets = Sheets.SelectedItems.Cast<Item<ViewSheet>>().ToList();
            if (Reference == null || plans.Count == 0 || sheets.Count == 0)
                return;

            var matches = sheets.Select(sheet => new
            {
                Sheet = sheet,
                Plans = plans.Where(plan => plan.MatchName.Length > 0 &&
                    (" " + sheet.MatchName + " ").IndexOf(" " + plan.MatchName + " ", StringComparison.Ordinal) >= 0).ToList()
            }).ToList();
            var hits = matches.SelectMany(match => match.Plans).ToLookup(plan => plan.Value.Id);

            var rows = matches.Where(match => match.Plans.Count == 1 && hits[match.Plans[0].Value.Id].Count() == 1)
                .Select(match => new BatchRow
                {
                    SourceId = match.Plans[0].Value.Id,
                    TargetSheetId = match.Sheet.Value.Id,
                    ViewName = match.Plans[0].Label,
                    SheetNumber = match.Sheet.Value.SheetNumber
                }).ToList();
            bool valid = batch.Validate(Operation.PlaceViews, rows, null, referenceSheet, default, default, false);
            var bySheet = rows.ToDictionary(row => row.TargetSheetId);
            var preview = matches.Select(match =>
            {
                bySheet.TryGetValue(match.Sheet.Value.Id, out var row);
                return new
                {
                    ViewName = string.Join(", ", match.Plans.Select(plan => plan.Label)),
                    SheetLabel = match.Sheet.Label,
                    Status = row?.Status ?? (match.Plans.Count == 0 ? "No matching plan"
                        : match.Plans.Count > 1 ? "Multiple matching plans" : "Plan matches multiple sheets")
                };
            }).Concat(plans.Where(plan => !hits.Contains(plan.Value.Id)).Select(plan => new
            {
                ViewName = plan.Label,
                SheetLabel = "",
                Status = "No matching sheet"
            })).ToList();

            Results.ItemsSource = preview;
            if (valid && rows.Count == preview.Count)
            {
                pending = rows;
                ApplyButton.IsEnabled = rows.Any(row => !row.AlreadyPlaced || row.NeedsTitleUpdate);
                StatusText.Text = ApplyButton.IsEnabled
                    ? $"{rows.Count} unique matches. Review the preview before applying."
                    : "All matching plans are already placed and their titles match.";
            }
            else
            {
                StatusText.Text = "Resolve the unmatched, ambiguous, or blocked rows before applying.";
            }
        }

        private void ApplyClick(object sender, RoutedEventArgs args)
        {
            if (pending == null || Reference == null)
                return;
            try
            {
                int count = batch.Apply(Operation.PlaceViews, pending, null, referenceSheet, default, default, Reference);
                MessageBox.Show(this, $"Updated {count} plan placement(s) or titles.", Title,
                    MessageBoxButton.OK, MessageBoxImage.Information);
                Close();
            }
            catch (Exception error)
            {
                MessageBox.Show(this, error.Message, Title, MessageBoxButton.OK, MessageBoxImage.Error);
            }
        }
    }
}
