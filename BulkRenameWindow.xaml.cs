using System;
using System.Collections.Generic;
using System.Linq;
using System.Windows;
using System.Windows.Interop;
using Autodesk.Revit.Attributes;
using Autodesk.Revit.DB;
using Autodesk.Revit.UI;

namespace RevitAreaBatch
{
    [Transaction(TransactionMode.Manual)]
    public sealed class OpenBulkRename : IExternalCommand
    {
        public Result Execute(ExternalCommandData data, ref string message, ElementSet elements)
        {
            var active = data.Application.ActiveUIDocument;
            if (active == null || active.Document.IsFamilyDocument || active.Document.IsReadOnly)
            {
                TaskDialog.Show("Bulk Rename", "Open an editable Revit project first.");
                return Result.Cancelled;
            }

            var window = new BulkRenameWindow(active.Document, active.ActiveView);
            new WindowInteropHelper(window) { Owner = data.Application.MainWindowHandle };
            window.ShowDialog();
            return Result.Succeeded;
        }
    }

    public partial class BulkRenameWindow : Window
    {
        private sealed class RenameItem
        {
            internal View View;
            public string Label => View is ViewSheet sheet ? sheet.SheetNumber + " · " + sheet.Name : View.Name;
        }

        private sealed class PreviewItem
        {
            public string Current { get; set; }
            public string Proposed { get; set; }
            public string Status { get; set; }
        }

        private readonly Batch batch;
        private readonly List<RenameItem> sheets;
        private readonly List<RenameItem> views;
        private List<BatchRow> changes;

        internal BulkRenameWindow(Document document, View activeView)
        {
            InitializeComponent();
            batch = new Batch(document);
            sheets = batch.Sheets.Where(sheet => !sheet.IsPlaceholder).Select(sheet => new RenameItem { View = sheet }).ToList();
            views = batch.RenamableViews.OrderBy(view => view.Name).Select(view => new RenameItem { View = view }).ToList();
            Mode.SelectedIndex = activeView is ViewSheet ? 0 : 1;
            RefreshItems();
            ItemsToRename.SelectedItem = ItemsToRename.Items.Cast<RenameItem>().FirstOrDefault(item => item.View.Id == activeView?.Id);
            Mode.SelectionChanged += (_, __) => RefreshItems();
            Search.TextChanged += (_, __) => RefreshItems();
            ItemsToRename.SelectionChanged += (_, __) => InvalidatePreview();
            foreach (var field in new[] { PrefixText, SuffixText, ReplaceText, WithText })
                field.TextChanged += (_, __) => InvalidatePreview();
        }

        private bool SyncTitles => Mode.SelectedIndex == 3;
        private bool RenumberSheets => Mode.SelectedIndex == 2;
        private Operation CurrentOperation => SyncTitles ? Operation.SyncPlanTitles
            : Mode.SelectedIndex == 1 ? Operation.RenameViews : Operation.RenameSheets;

        private void RefreshItems()
        {
            CurrentColumn.Header = SyncTitles ? "Current Title on Sheet" : RenumberSheets ? "Current sheet" : "Current name";
            ProposedColumn.Header = SyncTitles ? "New title (View Name)" : RenumberSheets ? "New sheet number" : "New name";
            foreach (var field in new[] { PrefixText, SuffixText, ReplaceText, WithText })
                field.IsEnabled = !SyncTitles;
            ModeHint.Text = SyncTitles
                ? "Copy the exact View Name into Title on Sheet for the selected plans."
                : "Replace is case-sensitive and runs before Prefix and Suffix. Leave With empty to remove the matched text.";
            string filter = Search.Text.Trim();
            IEnumerable<RenameItem> items = CurrentOperation == Operation.RenameSheets ? sheets : views;
            if (SyncTitles)
                items = views.Where(item => item.View is ViewPlan);
            ItemsToRename.ItemsSource = items.Where(item => item.Label.IndexOf(filter, StringComparison.OrdinalIgnoreCase) >= 0).ToList();
            InvalidatePreview();
        }

        private void InvalidatePreview()
        {
            changes = null;
            Results.ItemsSource = null;
            ApplyButton.IsEnabled = false;
            StatusText.Text = SyncTitles ? "Select plans and preview their titles."
                : RenumberSheets ? "Select sheets and preview the new numbers." : "Select items and preview the new names.";
        }

        private void ClearClick(object sender, RoutedEventArgs args)
        {
            PrefixText.Clear();
            SuffixText.Clear();
            ReplaceText.Clear();
            WithText.Clear();
            InvalidatePreview();
        }

        private void PreviewClick(object sender, RoutedEventArgs args)
        {
            InvalidatePreview();
            if (SyncTitles)
            {
                PreviewTitles();
                return;
            }

            if (ReplaceText.Text.Length == 0 && WithText.Text.Length > 0)
            {
                StatusText.Text = "Enter the text to replace.";
                return;
            }

            var rows = new List<BatchRow>();
            var preview = new List<PreviewItem>();
            foreach (RenameItem item in ItemsToRename.SelectedItems)
            {
                var sheet = item.View as ViewSheet;
                string name = RenumberSheets ? sheet.SheetNumber : item.View.Name;
                string replaced = ReplaceText.Text.Length == 0 ? name : name.Replace(ReplaceText.Text, WithText.Text);
                string proposed = (PrefixText.Text + replaced + SuffixText.Text).Trim();
                if (proposed != name)
                {
                    rows.Add(new BatchRow
                    {
                        SourceId = item.View.Id,
                        Existing = item.Label,
                        SheetNumber = RenumberSheets ? proposed : sheet?.SheetNumber,
                        SheetName = sheet == null || RenumberSheets ? null : proposed,
                        KeepSheetName = RenumberSheets,
                        ViewName = sheet == null ? proposed : null
                    });
                }
                else
                    preview.Add(new PreviewItem { Current = item.Label, Proposed = proposed, Status = "No change" });
            }

            bool valid = rows.Count > 0 && batch.Validate(CurrentOperation, rows, null, null, default, default, false);
            Results.ItemsSource = rows.Select(row => new PreviewItem
            {
                Current = row.Existing,
                Proposed = RenumberSheets ? row.SheetNumber : row.ViewName ?? row.SheetName,
                Status = row.Status
            }).Concat(preview).ToList();
            changes = valid ? rows : null;
            ApplyButton.IsEnabled = valid;
            string field = RenumberSheets ? "numbers" : "names";
            StatusText.Text = valid ? $"{rows.Count} {field} ready. Apply uses one Revit undo step."
                : rows.Count > 0 ? "Resolve the issues in the Status column."
                : preview.Count > 0 ? $"The selected {field} would stay the same." : "Select at least one sheet or view.";
        }

        private void PreviewTitles()
        {
            var rows = new List<BatchRow>();
            var preview = new List<PreviewItem>();
            foreach (RenameItem item in ItemsToRename.SelectedItems)
            {
                var plan = item.View;
                var parameter = Batch.GetTitleOnSheet(plan);
                string existing = parameter?.AsString();
                string status;
                if (existing == plan.Name)
                    status = "Already matches";
                else if (parameter == null || parameter.IsReadOnly)
                    status = "Locked or unavailable";
                else
                {
                    status = "Ready";
                    rows.Add(new BatchRow { Existing = plan.Name, View = plan, NeedsTitleUpdate = true });
                }
                preview.Add(new PreviewItem { Current = existing ?? "", Proposed = plan.Name, Status = status });
            }

            Results.ItemsSource = preview;
            changes = rows.Count > 0 ? rows : null;
            ApplyButton.IsEnabled = changes != null;
            StatusText.Text = preview.Count == 0 ? "Select at least one plan."
                : $"{rows.Count} of {preview.Count} selected titles ready to update.";
        }

        private void ApplyClick(object sender, RoutedEventArgs args)
        {
            if (changes == null)
                return;
            try
            {
                int count = batch.Apply(CurrentOperation, changes, null, null, default, default, null);
                string summary = SyncTitles ? $"Updated {count} Title on Sheet value(s)."
                    : RenumberSheets ? $"Renumbered {count} sheet(s)." : $"Renamed {count} item(s).";
                MessageBox.Show(this, summary, "Bulk Rename", MessageBoxButton.OK, MessageBoxImage.Information);
                Close();
            }
            catch (Exception error)
            {
                MessageBox.Show(this, error.Message, "Bulk Rename", MessageBoxButton.OK, MessageBoxImage.Error);
            }
        }
    }
}
