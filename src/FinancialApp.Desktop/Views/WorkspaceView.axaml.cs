using System.ComponentModel;
using Avalonia.Controls;
using FinancialApp.Desktop.ViewModels;
using NavigationPage = FinancialApp.Desktop.ViewModels.NavigationPage;

namespace FinancialApp.Desktop.Views;

public partial class WorkspaceView : UserControl
{
    private readonly Dictionary<NavigationPage, Control> pages = [];
    private MainWindowViewModel? model;
    private Control? current;

    public WorkspaceView()
    {
        InitializeComponent();
    }

    protected override void OnDataContextChanged(EventArgs e)
    {
        base.OnDataContextChanged(e);
        if (model != null)
        {
            model.PropertyChanged -= OnPageChanged;
        }

        model = DataContext as MainWindowViewModel;
        if (model != null)
        {
            model.PropertyChanged += OnPageChanged;
            ShowPage(model.CurrentPage);
        }
    }

    private void OnPageChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName == nameof(MainWindowViewModel.CurrentPage))
        {
            ShowPage(model!.CurrentPage);
        }
    }

    private void ShowPage(NavigationPage page)
    {
        if (current != null)
        {
            current.IsVisible = false;
        }

        // Keep visited views attached so drafts, selection and scroll position survive navigation.
        if (!pages.TryGetValue(page, out var view))
        {
            view = page switch
            {
                NavigationPage.Home => new HomeView(),
                NavigationPage.Transactions => new TransactionsView(),
                NavigationPage.Imports => new ImportsView(),
                NavigationPage.Accounts => new AccountsView(),
                NavigationPage.Reconciliation => new ReconciliationView(),
                NavigationPage.Reports => new ReportsView(),
                NavigationPage.Ledger => new LedgerView(),
                NavigationPage.Setup => new SetupView(),
                _ => throw new ArgumentOutOfRangeException(nameof(page))
            };
            pages.Add(page, view);
            Pages.Children.Add(view);
        }
        current = view;
        current.IsVisible = true;
    }
}
