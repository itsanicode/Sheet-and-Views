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
    public sealed class OpenCleanupPlanSheets : IExternalCommand
    {
        public Result Execute(ExternalCommandData data, ref string message, ElementSet elements)
        {
            var active = data.Application.ActiveUIDocument;
            if (active?.ActiveView is not ViewSheet sheet || sheet.IsPlaceholder || active.Document.IsReadOnly)
            {
                TaskDialog.Show("Clean Up Plan Sheets", "Open the editable sheet with your corrected reference plan.");
                return Result.Cancelled;
            }

            var window = new CleanupPlanSheetsWindow(sheet, active.Selection.GetElementIds());
            if (!window.HasReference)
            {
                TaskDialog.Show("Clean Up Plan Sheets", "The reference sheet needs a plan viewport.");
                return Result.Cancelled;
            }
            new WindowInteropHelper(window) { Owner = data.Application.MainWindowHandle };
            window.ShowDialog();
            return Result.Succeeded;
        }
    }

    public partial class CleanupPlanSheetsWindow : Window
    {
        private readonly Document document;
        private readonly List<PlanSheetCleanup.Item> items;
        private List<PlanSheetCleanup.Edit> preview;
        private XYZ referencePoint;
        private UV referenceTitle;

        internal CleanupPlanSheetsWindow(ViewSheet sheet, ICollection<ElementId> selected)
        {
            InitializeComponent();
            document = sheet.Document;
            var placed = new FilteredElementCollector(document).OfClass(typeof(Viewport)).Cast<Viewport>()
                .Select(viewport => new PlanSheetCleanup.Item
                {
                    Viewport = viewport,
                    Plan = document.GetElement(viewport.ViewId) as ViewPlan,
                    Sheet = document.GetElement(viewport.SheetId) as ViewSheet
                }).Where(item => item.Plan != null && item.Sheet != null)
                .OrderBy(item => item.Sheet.SheetNumber).ThenBy(item => item.Plan.Name).ToList();
            var references = placed.Where(item => item.Sheet.Id == sheet.Id).ToList();
            items = placed.Where(item => item.Sheet.Id != sheet.Id).ToList();
            Reference.ItemsSource = references;
            Reference.SelectedItem = references.FirstOrDefault(item => selected.Contains(item.Viewport.Id))
                ?? (references.Count == 1 ? references[0] : null);
            Targets.ItemsSource = items;
            Reference.SelectionChanged += (_, __) => InvalidatePreview();
            Anchor.SelectionChanged += (_, __) => InvalidatePreview();
            MarginText.TextChanged += (_, __) => InvalidatePreview();
            HideOutsideAnnotations.Checked += (_, __) => InvalidatePreview();
            HideOutsideAnnotations.Unchecked += (_, __) => InvalidatePreview();
            FitViewportTitles.Checked += (_, __) => InvalidatePreview();
            FitViewportTitles.Unchecked += (_, __) => InvalidatePreview();
            Targets.SelectionChanged += (_, __) => InvalidatePreview();
            FilterText.TextChanged += (_, __) =>
            {
                string filter = FilterText.Text.Trim();
                Targets.ItemsSource = items.Where(item => item.Label.IndexOf(filter, StringComparison.OrdinalIgnoreCase) >= 0).ToList();
            };
            InvalidatePreview();
        }

        internal bool HasReference => Reference.Items.Count > 0;
        private bool UseCenter => Anchor.SelectedIndex == 1;

        private void InvalidatePreview()
        {
            if (preview != null)
            {
                foreach (var edit in preview)
                    edit.Item.Status = "";
            }
            preview = null;
            ApplyButton.IsEnabled = false;
            StatusText.Text = "Filter target sheets or plans, select the viewports, then preview.";
        }

        private void PreviewClick(object sender, RoutedEventArgs args)
        {
            InvalidatePreview();
            if (Reference.SelectedItem is not PlanSheetCleanup.Item reference || Targets.SelectedItems.Count == 0)
                return;
            if (!double.TryParse(MarginText.Text, out double mm) || double.IsNaN(mm) || double.IsInfinity(mm) || mm < 0)
            {
                StatusText.Text = "Enter a nonnegative paper margin in millimeters.";
                return;
            }

            try
            {
                referencePoint = PlanSheetCleanup.CropAnchor(reference, UseCenter);
                bool fitTitles = FitViewportTitles.IsChecked == true;
                referenceTitle = fitTitles ? ViewportTitlePlacement.ReferencePosition(reference.Viewport, reference.Sheet) : null;
                double margin = UnitUtils.ConvertToInternalUnits(mm, UnitTypeId.Millimeters);
                preview = Targets.SelectedItems.Cast<PlanSheetCleanup.Item>()
                    .Select(item => PlanSheetCleanup.Preview(item, reference, referencePoint, margin, UseCenter,
                        HideOutsideAnnotations.IsChecked == true, fitTitles, referenceTitle)).ToList();
                int ready = preview.Count(edit => edit.Ready);
                ApplyButton.IsEnabled = ready > 0;
                StatusText.Text = $"{ready} of {preview.Count} selected viewports ready. Review the preview before applying.";
            }
            catch (Exception error)
            {
                StatusText.Text = error.Message;
            }
        }

        private void ApplyClick(object sender, RoutedEventArgs args)
        {
            if (preview == null)
                return;
            try
            {
                int count = PlanSheetCleanup.Apply(document, preview.Where(edit => edit.Ready).ToList(), referencePoint, UseCenter,
                    FitViewportTitles.IsChecked == true, referenceTitle);
                MessageBox.Show(this, $"Updated {count} plan viewport(s).", Title, MessageBoxButton.OK, MessageBoxImage.Information);
                Close();
            }
            catch (Exception error)
            {
                MessageBox.Show(this, error.Message, Title, MessageBoxButton.OK, MessageBoxImage.Error);
            }
        }
    }
}
