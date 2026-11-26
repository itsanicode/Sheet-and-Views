using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Interop;
using Autodesk.Revit.Attributes;
using Autodesk.Revit.DB;
using Autodesk.Revit.UI;

namespace RevitAreaBatch
{
    [Transaction(TransactionMode.Manual)]
    public sealed class OpenScopeRegions : IExternalCommand
    {
        public Result Execute(ExternalCommandData data, ref string message, ElementSet elements)
        {
            var active = data.Application.ActiveUIDocument;
            if (active == null || active.Document.IsFamilyDocument || active.Document.IsReadOnly)
            {
                TaskDialog.Show("Scope Boxes to Filled Regions", "Open an editable Revit project.");
                return Result.Cancelled;
            }

            var window = new ScopeRegionsWindow(active.Document, active.ActiveView?.Id);
            new WindowInteropHelper(window) { Owner = data.Application.MainWindowHandle };
            window.ShowDialog();
            return Result.Succeeded;
        }
    }

    public partial class ScopeRegionsWindow : Window
    {
        private sealed class Choice<T> where T : Element
        {
            internal T Element { get; set; }
            public string Label => Element.Name;
        }

        private readonly Document document;
        private readonly ElementId textType;
        private List<ScopeRegionGeometry.Footprint> pending;

        internal ScopeRegionsWindow(Document document, ElementId activeView)
        {
            InitializeComponent();
            this.document = document;
            textType = document.GetDefaultElementTypeId(ElementTypeGroup.TextNoteType);
            var sourceViews = new FilteredElementCollector(document).OfClass(typeof(View)).Cast<View>()
                .Where(view => !view.IsTemplate && (view is ViewPlan || view is View3D) &&
                    FilteredElementCollector.IsViewValidForElementIteration(document, view.Id))
                .Select(view => new Choice<View> { Element = view })
                .OrderBy(view => view.Label).ToList();
            SourcePlan.ItemsSource = sourceViews;
            SourcePlan.SelectedItem = sourceViews.FirstOrDefault(view =>
                string.Equals(view.Label, "Project Setup-01", StringComparison.OrdinalIgnoreCase));
            var targetPlans = sourceViews.Select(view => view.Element).OfType<ViewPlan>()
                .Where(plan => plan.GenLevel != null)
                .Select(plan => new Choice<ViewPlan> { Element = plan }).ToList();
            TargetPlan.ItemsSource = targetPlans;
            var sourceId = (SourcePlan.SelectedItem as Choice<View>)?.Element.Id;
            if (activeView != sourceId)
                TargetPlan.SelectedItem = targetPlans.FirstOrDefault(plan => plan.Element.Id == activeView);

            var types = new FilteredElementCollector(document).OfClass(typeof(FilledRegionType)).Cast<FilledRegionType>()
                .Select(type => new Choice<FilledRegionType> { Element = type }).OrderBy(type => type.Label).ToList();
            RegionType.ItemsSource = types;
            if (types.Count == 1)
                RegionType.SelectedIndex = 0;

            SourcePlan.SelectionChanged += (_, __) => LoadBoxes();
            RegionType.SelectionChanged += (_, __) => InvalidatePreview();
            TargetPlan.SelectionChanged += (_, __) => InvalidatePreview();
            Boxes.SelectionChanged += (_, __) => InvalidatePreview();
            LoadBoxes();
        }

        private void LoadBoxes()
        {
            InvalidatePreview();
            Boxes.ItemsSource = null;
            if (SourcePlan.SelectedItem is not Choice<View> source)
                return;

            try
            {
                var items = new FilteredElementCollector(document, source.Element.Id)
                    .OfCategory(BuiltInCategory.OST_VolumeOfInterest).WhereElementIsNotElementType()
                    .OrderBy(box => box.Name)
                    .Select(box => new ScopeRegionGeometry.BoxRow(box)).ToList();
                foreach (var item in items)
                    item.PropertyChanged += BoxChanged;
                Boxes.ItemsSource = items;
                if (items.Count == 0)
                    StatusText.Text = "No scope boxes were found in this source view.";
            }
            catch (Exception error)
            {
                StatusText.Text = error.Message;
            }
        }

        private void BoxChanged(object sender, PropertyChangedEventArgs args)
        {
            if (args.PropertyName == nameof(ScopeRegionGeometry.BoxRow.Text))
                InvalidatePreview();
        }

        private void InvalidatePreview()
        {
            pending = null;
            ApplyButton.IsEnabled = false;
            foreach (var row in Boxes.Items.OfType<ScopeRegionGeometry.BoxRow>())
                row.Status = "";
            StatusText.Text = "Select a source view, a target plan, a Filled Region type, and scope boxes.";
        }

        private void SelectAllClick(object sender, RoutedEventArgs args) => Boxes.SelectAll();

        private void PreviewClick(object sender, RoutedEventArgs args)
        {
            if (!Boxes.CommitEdit(DataGridEditingUnit.Cell, true) || !Boxes.CommitEdit(DataGridEditingUnit.Row, true))
                return;
            InvalidatePreview();
            if (TargetPlan.SelectedItem is not Choice<ViewPlan> targetChoice || RegionType.SelectedItem == null ||
                Boxes.SelectedItems.Count == 0)
                return;
            if (document.GetElement(textType) is not TextNoteType)
            {
                StatusText.Text = "Set a default text type in the Revit project first.";
                return;
            }

            var target = targetChoice.Element;
            try
            {
                var existing = ScopeRegionGeometry.ExistingBoxes(target);
                var candidates = Boxes.SelectedItems.Cast<ScopeRegionGeometry.BoxRow>().ToList();
                var ready = new List<ScopeRegionGeometry.Footprint>();
                foreach (var row in candidates)
                {
                    try
                    {
                        if (existing.Contains(row.Element.UniqueId))
                        {
                            row.Status = "Already generated on this plan";
                            continue;
                        }
                        if (string.IsNullOrWhiteSpace(row.Text))
                            throw new ArgumentException("Enter a label.");
                        ready.Add(ScopeRegionGeometry.Read(row, target));
                        row.Status = "Ready";
                    }
                    catch (Exception error)
                    {
                        row.Status = error.Message;
                    }
                }

                pending = ready;
                ApplyButton.IsEnabled = ready.Count > 0;
                StatusText.Text = $"{ready.Count} of {candidates.Count} selected scope boxes ready for '{target.Name}'.";
            }
            catch (Exception error)
            {
                StatusText.Text = error.Message;
            }
        }

        private void ApplyClick(object sender, RoutedEventArgs args)
        {
            if (pending == null || RegionType.SelectedItem is not Choice<FilledRegionType> type ||
                TargetPlan.SelectedItem is not Choice<ViewPlan> target)
                return;
            try
            {
                int count = ScopeRegionGeometry.Create(target.Element, type.Element.Id, textType, pending);
                MessageBox.Show(this, $"Created {count} labeled filled region(s) in '{target.Label}'.", Title, MessageBoxButton.OK, MessageBoxImage.Information);
                Close();
            }
            catch (Exception error)
            {
                MessageBox.Show(this, error.Message, Title, MessageBoxButton.OK, MessageBoxImage.Error);
            }
        }
    }
}
