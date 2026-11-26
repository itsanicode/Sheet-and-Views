using System;
using System.Reflection;
using System.Windows.Interop;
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
            button.ToolTip = "Create, rename, and place area plans and sheets in batches.";
            var align = (PushButton)panel.AddItem(new PushButtonData(
                "AlignGuideGrid", "Align to\nGuide Grid", Assembly.GetExecutingAssembly().Location,
                typeof(AlignGuideGrid).FullName));
            align.ToolTip = "Align model grid intersections in plan viewports to a guide grid on the active sheet.";
            return Result.Succeeded;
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
