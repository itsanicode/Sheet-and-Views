using System.Collections.Generic;
using System.Linq;
using System.Windows;
using Autodesk.Revit.DB;

namespace RevitAreaBatch
{
    public partial class GuideAlignWindow : Window
    {
        internal sealed class ViewportItem
        {
            public string Name { get; set; }
            internal Viewport Viewport { get; set; }
        }

        internal GuideAlignWindow(ViewSheet sheet, List<Element> guides, List<ViewportItem> viewports,
            ICollection<ElementId> preselected)
        {
            InitializeComponent();
            SheetLabel.Text = sheet.SheetNumber + " · " + sheet.Name;
            Guides.ItemsSource = guides;
            var assigned = sheet.get_Parameter(BuiltInParameter.SHEET_GUIDE_GRID);
            if (assigned?.StorageType == StorageType.ElementId)
                Guides.SelectedItem = guides.FirstOrDefault(g => g.Id == assigned.AsElementId());
            if (Guides.SelectedItem == null && guides.Count == 1)
                Guides.SelectedIndex = 0;
            Viewports.ItemsSource = viewports;
            foreach (var item in viewports.Where(item => preselected.Contains(item.Viewport.Id)))
                Viewports.SelectedItems.Add(item);
            if (Viewports.SelectedItems.Count == 0 && viewports.Count == 1)
                Viewports.SelectedIndex = 0;
        }

        internal Element Guide => (Element)Guides.SelectedItem;
        internal List<Viewport> Targets => Viewports.SelectedItems.Cast<ViewportItem>().Select(item => item.Viewport).ToList();
        internal string Vertical => VerticalName.Text.Trim();
        internal string Horizontal => HorizontalName.Text.Trim();

        private void AlignClick(object sender, RoutedEventArgs args)
        {
            if (Guide == null || Viewports.SelectedItems.Count == 0)
            {
                Status.Text = "Select a guide grid and at least one plan viewport.";
                return;
            }
            DialogResult = true;
        }
    }
}
