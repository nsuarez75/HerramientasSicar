using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using HerramientasSICAR.Core.Expected;
using HerramientasSICAR.ViewModels;

namespace HerramientasSICAR.Views
{
    public partial class DiagExpectedView : UserControl
    {
        public DiagExpectedView()
        {
            InitializeComponent();
            // La columna de nombres y la fila de pasos siguen a la tabla al desplazarla.
            CellsScroll.ScrollChanged += (_, __) =>
            {
                NamesScroll.Offset = NamesScroll.Offset.WithY(CellsScroll.Offset.Y);
                HeaderScroll.Offset = HeaderScroll.Offset.WithX(CellsScroll.Offset.X);
            };
            NamesScroll.ScrollChanged += (_, __) =>
            {
                if (NamesScroll.Offset.Y != CellsScroll.Offset.Y)
                    CellsScroll.Offset = CellsScroll.Offset.WithY(NamesScroll.Offset.Y);
            };
        }

        // Clic en una casilla: se enfoca (para escribir la letra) y sale el menú con los valores y su significado.
        private void OnCellPressed(object sender, PointerPressedEventArgs e)
        {
            if (sender is not Border border || border.DataContext is not ExpectedCellRow cell || !border.IsEffectivelyEnabled)
                return;
            border.Focus();
            var menu = new MenuFlyout();
            foreach (var option in cell.Options)
            {
                var item = new MenuItem { Header = option.Menu, FontWeight = option.Value == cell.Value ? Avalonia.Media.FontWeight.Bold : Avalonia.Media.FontWeight.Normal };
                char value = option.Value;
                item.Click += (_, __) => cell.Value = value;
                menu.Items.Add(item);
            }
            if (cell.IsEdited)
            {
                menu.Items.Add(new Separator());
                var reset = new MenuItem { Header = L.T("Volver al calculado") + "  (" + cell.Calculated.Value + ")" };
                reset.Click += (_, __) => cell.ResetCommand.Execute(null);
                menu.Items.Add(reset);
            }
            menu.ShowAt(border);
            e.Handled = true;
        }

        // Supr o Retroceso: sin vigilar.
        private void OnCellKeyDown(object sender, KeyEventArgs e)
        {
            if (sender is Border { DataContext: ExpectedCellRow cell } && e.Key is Key.Delete or Key.Back)
            {
                cell.TrySet(ExpectedChars.Empty);
                e.Handled = true;
            }
        }

        // La letra del valor (h, w, H, W, 1, 0, +, -, espacio).
        private void OnCellTextInput(object sender, TextInputEventArgs e)
        {
            if (sender is Border { DataContext: ExpectedCellRow cell } && e.Text is { Length: 1 } text && cell.TrySet(text[0]))
                e.Handled = true;
        }
    }
}
