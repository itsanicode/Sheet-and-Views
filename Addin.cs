using System;
using System.Reflection;
using System.Windows.Interop;
using System.Windows.Media.Imaging;
using Autodesk.Revit.Attributes;
using Autodesk.Revit.DB;
using Autodesk.Revit.UI;

namespace RevitAreaBatch
{
    public sealed class Addin : IExternalApplication
    {
        public Result OnStartup(UIControlledApplication application)
        {
            var panel = application.CreateRibbonPanel("Area Batch");
            var button = (PushButton)panel.AddItem(new PushButtonData(
                "AreaBatch", "Area\nBatch", Assembly.GetExecutingAssembly().Location,
                typeof(OpenAreaBatch).FullName));
            SetButtonImages(button, "AreaBatch");
            button.ToolTip = "Create, rename, and place area plans and sheets in batches.";
            var place = (PushButton)panel.AddItem(new PushButtonData(
                "PlaceFromReference", "Place from\nReference", Assembly.GetExecutingAssembly().Location,
                typeof(OpenPlaceFromReference).FullName));
            SetButtonImages(place, "AreaBatch");
            place.ToolTip = "Match selected plans to selected sheets by name and copy a reference viewport's placement.";
            var rename = (PushButton)panel.AddItem(new PushButtonData(
                "BulkRename", "Bulk\nRename", Assembly.GetExecutingAssembly().Location,
                typeof(OpenBulkRename).FullName));
            SetButtonImages(rename, "AreaBatch");
            rename.ToolTip = "Add prefixes or suffixes and replace text in selected sheet names, sheet numbers, or view names.";
            var matchRange = (PushButton)panel.AddItem(new PushButtonData(
                "MatchViewRange", "Match View\nRange", Assembly.GetExecutingAssembly().Location,
                typeof(OpenMatchViewRange).FullName));
            SetButtonImages(matchRange, "AreaBatch");
            matchRange.ToolTip = "Copy a reference plan's view range to selected plans on the same level.";
            var cleanup = (PushButton)panel.AddItem(new PushButtonData(
                "CleanupPlanSheets", "Clean Up\nPlan Sheets", Assembly.GetExecutingAssembly().Location,
                typeof(OpenCleanupPlanSheets).FullName));
            SetButtonImages(cleanup, "AreaBatch");
            cleanup.ToolTip = "Shorten view-specific grid ends and align plan crops to a corrected sheet.";
            var scopeRegions = (PushButton)panel.AddItem(new PushButtonData(
                "ScopeRegions", "Scope Box\nRegions", Assembly.GetExecutingAssembly().Location,
                typeof(OpenScopeRegions).FullName));
            SetButtonImages(scopeRegions, "AreaBatch");
            scopeRegions.ToolTip = "Create labeled filled regions from existing scope boxes in a selected target plan.";
            return Result.Succeeded;
        }

        private static void SetButtonImages(PushButton button, string mark)
        {
            button.Image = LoadIcon(mark, 16);
            button.LargeImage = LoadIcon(mark, 32);
        }

        private static BitmapImage LoadIcon(string mark, int size)
        {
            var image = new BitmapImage(new Uri(
                $"pack://application:,,,/RevitAreaBatch;component/Assets/{mark}{size}.png",
                UriKind.Absolute));
            image.Freeze();
            return image;
        }

        public Result OnShutdown(UIControlledApplication application) => Result.Succeeded;
    }

    [Transaction(TransactionMode.Manual)]
    public sealed class OpenAreaBatch : IExternalCommand
    {
        public Result Execute(ExternalCommandData data, ref string message, ElementSet elements)
        {
            var active = data.Application.ActiveUIDocument;
            if (active == null || active.Document.IsFamilyDocument || active.Document.IsReadOnly)
            {
                TaskDialog.Show("Area Batch", "Open an editable Revit project first.");
                return Result.Cancelled;
            }

            var window = new BatchWindow(active.Document, active.ActiveView);
            new WindowInteropHelper(window) { Owner = data.Application.MainWindowHandle };
            window.ShowDialog();
            return Result.Succeeded;
        }
    }
}
