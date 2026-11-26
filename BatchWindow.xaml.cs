using System;
using System.Collections.Generic;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using Autodesk.Revit.DB;
using Visibility = System.Windows.Visibility;

namespace RevitAreaBatch
{
    public partial class BatchWindow : Window
    {
        private readonly Document document;
        private Batch batch;
        private List<BatchRow> rows;
        private bool refreshing;

        private sealed class Choice<T>
        {
            public Choice(T item, string label) { Item = item; Label = label; }
            public T Item { get; }
            public string Label { get; }
        }

        internal BatchWindow(Document document, View activeView)
        {
            InitializeComponent();
            this.document = document;
            RevitYear.Text = "Revit " + document.Application.VersionNumber;
            SetupChoices(Mode, new[]
            {
                new Choice<Operation>(Operation.CreateViews, "Create plan views"),
                new Choice<Operation>(Operation.CreateSheets, "Create sheets"),
                new Choice<Operation>(Operation.PlaceViews, "Match and place plans"),
                new Choice<Operation>(Operation.RenameViews, "Rename plan views"),
                new Choice<Operation>(Operation.RenameSheets, "Rename / renumber sheets")
            });
            RefreshProject(activeView as ViewPlan, activeView as ViewSheet);
            UpdateMode();
            Mode.SelectionChanged += (_, __) => UpdateMode();
            SourcePlan.SelectionChanged += (_, __) => UpdatePlan();
            SourceSheet.SelectionChanged += (_, __) => UpdateSheet();
            SourceViewport.SelectionChanged += (_, __) => InvalidatePreview();
            DuplicateMode.SelectionChanged += (_, __) => InvalidatePreview();
            foreach (var text in new[] { Areas, LevelText, ExistingPattern, ViewPattern, NumberPattern, NamePattern, ScopePattern })
                text.TextChanged += (_, __) => InvalidatePreview();
        }

        private Operation CurrentOperation => Selected<Operation>(Mode);
        private ViewPlan Plan => Selected<ViewPlan>(SourcePlan);
        private ViewSheet Sheet => Selected<ViewSheet>(SourceSheet);
        private Viewport Reference => Selected<Viewport>(SourceViewport);

        private static T Selected<T>(ComboBox control) =>
            control.SelectedItem is Choice<T> choice ? choice.Item : default;

        private static void SetupChoices<T>(ComboBox control, IEnumerable<Choice<T>> choices)
        {
            control.DisplayMemberPath = nameof(Choice<T>.Label);
            control.ItemsSource = choices.ToList();
            control.SelectedIndex = -1;
            if (typeof(T).IsEnum)
                control.SelectedIndex = 0;
        }

        private void RefreshProject(ViewPlan plan, ViewSheet sheet)
        {
            refreshing = true;
            try
            {
                batch = new Batch(document);
                SetupChoices(SourcePlan, batch.Plans.Select(v => new Choice<ViewPlan>(v, v.Name)));
                SetupChoices(SourceSheet, batch.Sheets.Where(s => !s.IsPlaceholder)
                    .Select(s => new Choice<ViewSheet>(s, s.SheetNumber + "  ·  " + s.Name)));
                SourcePlan.SelectedItem = SourcePlan.Items.Cast<Choice<ViewPlan>>().FirstOrDefault(c => c.Item.Id == plan?.Id);
                SourceSheet.SelectedItem = SourceSheet.Items.Cast<Choice<ViewSheet>>().FirstOrDefault(c => c.Item.Id == sheet?.Id);
                if (plan == null && sheet != null)
                    SelectPlanFromSheet();
                ScopeColumn.ItemsSource = batch.Scopes;
                FillViewports();
                if (string.IsNullOrWhiteSpace(LevelText.Text))
                    LevelText.Text = Plan?.GenLevel?.Name.ToUpperInvariant() ?? "";
            }
            finally
            {
                refreshing = false;
            }
        }

        private void UpdatePlan()
        {
            if (refreshing)
                return;
            if (Plan?.GenLevel != null)
                LevelText.Text = Plan.GenLevel.Name.ToUpperInvariant();
            InvalidatePreview();
        }

        private void UpdateSheet()
        {
            if (refreshing)
                return;
            FillViewports();
            if (Plan == null)
                SelectPlanFromSheet();
            InvalidatePreview();
        }

        private void SelectPlanFromSheet()
        {
            if (Sheet == null)
                return;
            var placed = new HashSet<ElementId>(Sheet.GetAllPlacedViews());
            var matches = SourcePlan.Items.Cast<Choice<ViewPlan>>()
                .Where(c => placed.Contains(c.Item.Id)).Take(2).ToList();
            if (matches.Count == 1)
                SourcePlan.SelectedItem = matches[0];
        }

        private void FillViewports()
        {
            var previous = Reference?.Id;
            var choices = (Sheet?.GetAllViewports() ?? Array.Empty<ElementId>())
                .Select(id => (Viewport)document.GetElement(id))
                .Select(v => new Choice<Viewport>(v, document.GetElement(v.ViewId)?.Name ?? v.Id.Value.ToString()))
                .OrderBy(v => v.Label).ToList();
            SetupChoices(SourceViewport, choices);
            SourceViewport.SelectedItem = choices.FirstOrDefault(c => c.Item.Id == previous)
                ?? (choices.Count == 1 ? choices[0] : null);
        }

        private void UpdateMode()
        {
            var mode = CurrentOperation;
            bool newViews = mode == Operation.CreateViews;
            bool newSheets = mode == Operation.CreateSheets;
            bool place = mode == Operation.PlaceViews;
            bool renameViews = mode == Operation.RenameViews;
            bool renameSheets = mode == Operation.RenameSheets;
            PlanPanel.Visibility = Visible(newViews || place || renameViews);
            SheetPanel.Visibility = Visible(newSheets || place || renameSheets);
            ViewportPanel.Visibility = Visible(place);
            DuplicatePanel.Visibility = Visible(newViews || newSheets);
            ExistingPanel.Visibility = ExistingColumn.Visibility = Visible(renameViews || renameSheets);
            ViewPanel.Visibility = ViewColumn.Visibility = Visible(newViews || place || renameViews);
            NumberPanel.Visibility = NumberColumn.Visibility = Visible(newSheets || place || renameSheets);
            NamePanel.Visibility = NameColumn.Visibility = Visible(newSheets || renameSheets);
            ScopePanel.Visibility = ScopeColumn.Visibility = Visible(newViews);
            ExistingLabel.Content = renameSheets ? "Current sheet number pattern" : "Current plan name pattern";
            ViewLabel.Content = place ? "Plan name to match" : "New plan name pattern";
            NumberLabel.Content = place ? "Sheet number to match" : "New sheet number pattern";
            ExistingPattern.Text = renameSheets ? NumberPattern.Text : ViewPattern.Text;
            if (newViews)
                SetupChoices(DuplicateMode, new[]
                {
                    new Choice<ViewDuplicateOption>(ViewDuplicateOption.Duplicate, "Independent · without detailing"),
                    new Choice<ViewDuplicateOption>(ViewDuplicateOption.WithDetailing, "Independent · with detailing"),
                    new Choice<ViewDuplicateOption>(ViewDuplicateOption.AsDependent, "Dependent")
                });
            if (newSheets)
                SetupChoices(DuplicateMode, new[]
                {
                    new Choice<SheetDuplicateOption>(SheetDuplicateOption.DuplicateEmptySheet, "Empty sheet"),
                    new Choice<SheetDuplicateOption>(SheetDuplicateOption.DuplicateSheetWithDetailing, "Sheet with detailing")
                });
            InvalidatePreview();
        }

        private static Visibility Visible(bool show) => show ? Visibility.Visible : Visibility.Collapsed;

        private void InvalidatePreview()
        {
            if (refreshing)
                return;
            rows = null;
            PreviewGrid.ItemsSource = null;
            ApplyButton.IsEnabled = false;
            StatusText.Text = "Set up the batch, then select Preview. Double-click an editable cell to override a value.";
        }

        private void PreviewClick(object sender, RoutedEventArgs args)
        {
            InvalidatePreview();
            try
            {
                var operation = CurrentOperation;
                if (operation == Operation.CreateViews && Plan == null)
                    throw new ArgumentException("Select a source plan.");
                if ((operation == Operation.CreateSheets || operation == Operation.PlaceViews) && Sheet == null)
                    throw new ArgumentException("Select a source or reference sheet.");
                if (operation == Operation.PlaceViews && Reference == null)
                    throw new ArgumentException("Select a reference viewport. The reference sheet must contain a viewport.");
                var preview = Naming.ParseAreas(Areas.Text).Select(CreateRow).ToList();
                rows = preview;
                ValidateRows();
                PreviewGrid.ItemsSource = rows;
                ApplyButton.IsEnabled = true;
            }
            catch (Exception exception)
            {
                InvalidatePreview();
                StatusText.Text = exception.Message;
            }
        }

        private BatchRow CreateRow(string area)
        {
            var operation = CurrentOperation;
            var values = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
            {
                ["Area"] = area,
                ["Level"] = LevelText.Text.Trim(),
                ["ViewName"] = Plan?.Name,
                ["SheetNumber"] = Sheet?.SheetNumber,
                ["SheetName"] = Sheet?.Name
            };
            var row = new BatchRow { Area = area, ScopeId = ElementId.InvalidElementId };
            if (operation == Operation.RenameViews || operation == Operation.RenameSheets)
            {
                row.Existing = Naming.Expand(ExistingPattern.Text, values);
                values["Current"] = row.Existing;
            }
            if (operation == Operation.CreateViews || operation == Operation.PlaceViews || operation == Operation.RenameViews)
                row.ViewName = Naming.Expand(ViewPattern.Text, values);
            if (operation == Operation.CreateSheets || operation == Operation.PlaceViews || operation == Operation.RenameSheets)
                row.SheetNumber = Naming.Expand(NumberPattern.Text, values);
            if (operation == Operation.CreateSheets || operation == Operation.RenameSheets)
                row.SheetName = Naming.Expand(NamePattern.Text, values);
            if (operation == Operation.CreateViews && !string.IsNullOrWhiteSpace(ScopePattern.Text))
            {
                string scope = Naming.Expand(ScopePattern.Text, values);
                var matches = batch.Scopes.Where(s => string.Equals(s.Name, scope, StringComparison.OrdinalIgnoreCase))
                    .Take(2).ToList();
                row.ScopeId = matches.Count == 1 ? matches[0].Id : null;
                row.ScopePattern = scope;
            }
            return row;
        }

        private bool ValidateRows()
        {
            bool valid = batch.Validate(CurrentOperation, rows, Plan, Sheet, Selected<ViewDuplicateOption>(DuplicateMode),
                Selected<SheetDuplicateOption>(DuplicateMode));
            PreviewGrid.Items.Refresh();
            StatusText.Text = valid
                ? $"{rows.Count} rows ready to review. Each batch is a single Revit undo step."
                : "Review the Status column. Every row must pass validation before the batch can run.";
            return valid;
        }

        private void ApplyClick(object sender, RoutedEventArgs args)
        {
            if (rows == null || !PreviewGrid.CommitEdit(DataGridEditingUnit.Cell, true)
                             || !PreviewGrid.CommitEdit(DataGridEditingUnit.Row, true))
                return;
            try
            {
                if (!ValidateRows())
                    return;

                var plan = Plan;
                var sheet = Sheet;
                int total = rows.Count;
                int count = batch.Apply(CurrentOperation, rows, plan, sheet,
                    Selected<ViewDuplicateOption>(DuplicateMode), Selected<SheetDuplicateOption>(DuplicateMode), Reference);
                RefreshProject(plan, sheet);
                InvalidatePreview();
                StatusText.Text = count == 0 ? "All matching plans were already on their target sheets." :
                    $"Batch complete. {count} of {total} rows applied.";
            }
            catch (Exception exception)
            {
                MessageBox.Show(this, exception.Message, "Area Batch", MessageBoxButton.OK, MessageBoxImage.Error);
            }
        }

    }
}
