using System.Linq;
using System.Windows;
using CAIME.ViewModels;

namespace CAIME.Windows
{
    public partial class DatabaseSwatchesWindow : Window
    {
        private readonly DatabaseSwatchesViewModel _viewModel;

        public DatabaseSwatchesWindow(DatabaseSwatchesViewModel viewModel)
        {
            InitializeComponent();

            _viewModel  = viewModel;
            DataContext = viewModel;
        }

        private void OkButton_Click(object sender, RoutedEventArgs e)
        {
            if (_viewModel.HasChanges)
            {
                var painted = _viewModel.PaintedRemovals;
                if (painted.Count > 0)
                {
                    var hexes  = painted.Sum(s => s.HexCount);
                    var result = MessageBox.Show(this,
                        $"{painted.Count} of the swatches you are removing are painted on {hexes} hex(es): " +
                        $"{string.Join(", ", painted.Take(5).Select(s => s.Key))}{(painted.Count > 5 ? ", ..." : string.Empty)}.\n\n" +
                        "Those hexes will be left with none. Remove them anyway?",
                        "Remove painted swatches", MessageBoxButton.YesNo, MessageBoxImage.Warning);

                    if (result != MessageBoxResult.Yes)
                    {
                        return;
                    }
                }

                _viewModel.Apply();
            }

            DialogResult = true;
        }
    }
}
