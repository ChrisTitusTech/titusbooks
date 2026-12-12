using Avalonia.Controls;

namespace FinancialApp.Desktop.Views;

public partial class MainWindow : Window
{
    public MainWindow()
    {
        InitializeComponent();
    }

    public void ShowSettingsError()
    {
        Title = "TitusBooks - Configuration error";
        StartupProgress.IsVisible = false;
        StartupMessage.Text = "Could not load settings. Check your TitusBooks settings file and restart the app.";
    }
}
