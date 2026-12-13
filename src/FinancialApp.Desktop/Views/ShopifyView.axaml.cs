using Avalonia.Controls;

namespace FinancialApp.Desktop.Views;

public partial class ShopifyView : UserControl
{
    public ShopifyView()
    {
        InitializeComponent();
        ResultsPanel.PropertyChanged += (_, change) =>
        {
            if (change.Property == IsVisibleProperty && ResultsPanel.IsVisible)
                ResultRows.ScrollToHome();
        };
    }
}
