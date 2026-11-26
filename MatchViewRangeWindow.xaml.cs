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
    public sealed class OpenMatchViewRange : IExternalCommand
    {
        public Result Execute(ExternalCommandData data, ref string message, ElementSet elements)
        {
            var active = data.Application.ActiveUIDocument;
            if (active == null || active.Document.IsFamilyDocument || active.Document.IsReadOnly)
            {
                TaskDialog.Show("Match View Range", "Open an editable Revit project first.");
                return Result.Cancelled;
            }

            var window = new MatchViewRangeWindow(active.Document, active.ActiveView.Id);
            new WindowInteropHelper(window) { Owner = data.Application.MainWindowHandle };
            window.ShowDialog();
            return Result.Succeeded;
        }
    }

    public partial class MatchViewRangeWindow : Window
    {
        private static readonly PlanViewPlane[] Planes =
        {
            PlanViewPlane.TopClipPlane, PlanViewPlane.CutPlane,
            PlanViewPlane.BottomClipPlane, PlanViewPlane.ViewDepthPlane
        };

        private sealed class PlanItem
        {
            internal ViewPlan Plan { get; set; }
            public string Label => $"{Plan.Name}  ·  {Plan.GenLevel.Name}";
        }

        private sealed class TargetItem
        {
            internal ViewPlan Plan { get; set; }
            internal bool Ready { get; set; }
            public string Name => Plan.Name;
            public string Status { get; set; }
        }

        private readonly Document document;
        private readonly List<PlanItem> plans;

        internal MatchViewRangeWindow(Document document, ElementId activeView)
        {
            InitializeComponent();
            this.document = document;
            plans = new FilteredElementCollector(document).OfClass(typeof(ViewPlan)).Cast<ViewPlan>()
                .Where(plan => !plan.IsTemplate && plan.GenLevel != null &&
                    (plan.ViewType == ViewType.FloorPlan || plan.ViewType == ViewType.CeilingPlan ||
                     plan.ViewType == ViewType.EngineeringPlan))
                .OrderBy(plan => plan.Name, StringComparer.OrdinalIgnoreCase)
                .Select(plan => new PlanItem { Plan = plan }).ToList();

            ReferencePlan.ItemsSource = plans;
            TargetPlans.SelectionChanged += (_, __) => UpdateSelection();
            ReferencePlan.SelectionChanged += (_, __) => RefreshTargets();
            ReferencePlan.SelectedItem = plans.FirstOrDefault(item => item.Plan.Id == activeView);
            RefreshTargets();
        }

        private ViewPlan Reference => (ReferencePlan.SelectedItem as PlanItem)?.Plan;

        private void RefreshTargets()
        {
            TargetPlans.ItemsSource = null;
            var reference = Reference;
            if (reference == null)
            {
                TargetHint.Text = "Select a reference plan to see plans on its level.";
            }
            else
            {
                TargetHint.Text = $"{reference.GenLevel.Name} · Use Ctrl or Shift to select multiple target plans.";
                try
                {
                    using (var range = reference.GetViewRange())
                    {
                        TargetPlans.ItemsSource = plans
                            .Where(item => item.Plan.Id != reference.Id && item.Plan.GenLevel.Id == reference.GenLevel.Id)
                            .Select(item => Inspect(item.Plan, range)).ToList();
                    }
                }
                catch (Exception error)
                {
                    TargetHint.Text = "Could not read the reference view range. " + error.Message;
                }
            }
            UpdateSelection();
        }

        private TargetItem Inspect(ViewPlan target, PlanViewRange source)
        {
            var item = new TargetItem { Plan = target };
            try
            {
                using (var proposed = target.GetViewRange())
                {
                    if (Planes.All(plane => proposed.GetLevelId(plane) == source.GetLevelId(plane) &&
                        Math.Abs(proposed.GetOffset(plane) - source.GetOffset(plane)) < 1e-9))
                    {
                        item.Status = "Already matches";
                        return item;
                    }

                    var rangeParam = new ElementId(BuiltInParameter.PLAN_VIEW_RANGE);
                    var template = document.GetElement(target.ViewTemplateId) as View;
                    if (template != null && template.GetTemplateParameterIds().Contains(rangeParam) &&
                        !template.GetNonControlledTemplateParameterIds().Contains(rangeParam))
                    {
                        item.Status = $"Controlled by template '{template.Name}'";
                        return item;
                    }

                    if (target.GetPrimaryViewId() != ElementId.InvalidElementId || target.GetDependentViewIds().Count > 0)
                    {
                        item.Status = "View Range is shared with dependent views";
                        return item;
                    }

                    CopyPlanes(source, proposed);
                    var errors = target.CheckPlanViewRangeValidity(proposed);
                    if (errors.Count > 0)
                    {
                        item.Status = "Revit rejects this range for the target";
                        return item;
                    }

                    item.Status = "Ready";
                    item.Ready = true;
                }
            }
            catch (Exception error)
            {
                item.Status = error.Message;
            }
            return item;
        }

        private static void CopyPlanes(PlanViewRange source, PlanViewRange target)
        {
            foreach (var plane in Planes)
            {
                target.SetLevelId(plane, source.GetLevelId(plane));
                target.SetOffset(plane, source.GetOffset(plane));
            }
        }

        private void SelectReady(object sender, RoutedEventArgs args)
        {
            TargetPlans.SelectedItems.Clear();
            foreach (var row in TargetPlans.Items.Cast<TargetItem>().Where(item => item.Ready))
                TargetPlans.SelectedItems.Add(row);
        }

        private void UpdateSelection()
        {
            int selected = TargetPlans.SelectedItems.Count;
            int ready = TargetPlans.SelectedItems.Cast<TargetItem>().Count(row => row.Ready);
            ApplyButton.IsEnabled = ready > 0;
            StatusText.Text = selected > 0
                ? $"{ready} of {selected} selected plans will update."
                : TargetPlans.Items.Count == 0 ? "No target plans listed." : "Select the plans to update.";
        }

        private void ApplyClick(object sender, RoutedEventArgs args)
        {
            var reference = Reference;
            var selected = TargetPlans.SelectedItems.Cast<TargetItem>().Where(row => row.Ready).ToList();
            if (reference == null || selected.Count == 0)
                return;

            ViewPlan current = null;
            try
            {
                using (var source = reference.GetViewRange())
                using (var transaction = new Transaction(document, "Match View Range"))
                {
                    if (transaction.Start() != TransactionStatus.Started)
                        throw new InvalidOperationException("Revit could not start the update.");

                    foreach (var row in selected)
                    {
                        current = row.Plan;
                        if (current.GenLevel?.Id != reference.GenLevel?.Id || !Inspect(current, source).Ready)
                            throw new InvalidOperationException("The target is no longer ready. Review the target list.");
                        using (var proposed = current.GetViewRange())
                        {
                            CopyPlanes(source, proposed);
                            current.SetViewRange(proposed);
                        }
                    }

                    current = null;
                    if (transaction.Commit() != TransactionStatus.Committed)
                        throw new InvalidOperationException("Revit did not save the range changes.");
                }
                RefreshTargets();
                StatusText.Text = $"Updated {selected.Count} plan view(s).";
            }
            catch (Exception error)
            {
                string plan = current == null ? "" : current.Name + ". ";
                MessageBox.Show(this, plan + error.Message, "Match View Range", MessageBoxButton.OK, MessageBoxImage.Error);
                RefreshTargets();
            }
        }
    }
}
