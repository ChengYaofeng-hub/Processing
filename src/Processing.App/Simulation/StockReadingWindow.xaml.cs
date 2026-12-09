using System.Windows;
using System.Windows.Controls;
using Processing.Core.Engine;

namespace Processing.App.Simulation;

public partial class StockReadingWindow : Window
{
    private readonly Action<string, StockReading> _apply;

    internal StockReadingWindow(IReadOnlyDictionary<string, StockReading> stocks, Action<string, StockReading> apply)
    {
        _apply = apply;
        InitializeComponent();
        StockChoice.ItemsSource = stocks;
        StockChoice.SelectedIndex = 0;
    }

    private void Stock_Changed(object sender, SelectionChangedEventArgs e)
    {
        if (StockChoice.SelectedItem is not KeyValuePair<string, StockReading> entry)
            return;
        RemainingBox.Text = SimulationSettings.Number(entry.Value.RemainingSheets);
        TopZBox.Text = SimulationSettings.Number(entry.Value.TopMachineZMm);
    }

    private void Apply_Click(object sender, RoutedEventArgs e)
    {
        if (StockChoice.SelectedItem is not KeyValuePair<string, StockReading> entry)
            return;
        try
        {
            _apply(entry.Key, new(SimulationSettings.Integer(RemainingBox.Text, "剩余片数"),
                SimulationSettings.Decimal(TopZBox.Text, "顶面 Z")));
            DialogResult = true;
        }
        catch (Exception error) when (error is EngineConfigurationException or InvalidOperationException)
        {
            ReadingNotice.Text = error.Message;
        }
    }
}
