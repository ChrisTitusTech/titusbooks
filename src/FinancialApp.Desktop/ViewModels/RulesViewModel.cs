using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using FinancialApp.Core.Api;
using FinancialApp.Core.Categorization;

namespace FinancialApp.Desktop.ViewModels;

public sealed record RuleListItem(CategorizationRuleSummary Rule, string Category, int Matches)
{
    public string State => Rule.IsActive ? "Active" : "Disabled";
    public string Details => $"Priority {Rule.Priority}   /   {Matches} linked";
    public string Condition => Rule.MatchField == SimilarTransactions.RuleField
        ? $"Merchant = {MerchantScope.Parse(Rule.MatchValue).Merchant}"
        : Rule.MatchField == "amount" ? $"Amount {(Rule.MatchOperator == "amount_between" ? "between" : "equals")} {Rule.MatchValue}"
        : $"{Rule.MatchField.Replace('_', ' ')} {Rule.MatchOperator.Replace('_', ' ')} {Rule.MatchValue}";
}

public sealed partial class RulesViewModel(Guid company, TitusBooksApiClient api, Func<Task> refreshInbox) : ViewModelBase
{
    private List<RuleListItem> all = [];
    private CreateCategorizationRuleCommand? savedDraft;
    private bool updatingList;

    [ObservableProperty] private IReadOnlyList<AccountSummary> accounts = [];
    [ObservableProperty] private IReadOnlyList<RuleListItem> visibleRules = [];
    [ObservableProperty] private RuleListItem? selected;
    [ObservableProperty] private string search = "";
    [ObservableProperty] private string filter = "All";
    [ObservableProperty] private RuleEditor editor = new(null, []);
    [ObservableProperty] private string message = "";
    [ObservableProperty] private bool busy;
    [ObservableProperty] private bool confirmDelete;
    [ObservableProperty] private bool canApply;
    [ObservableProperty] private bool canDelete;
    [ObservableProperty] private IReadOnlyList<ImportedTransactionSummary> preview = [];
    public IReadOnlyList<string> Filters { get; } = ["All", "Active", "Disabled"];
    public string CountLabel => all.Count == 1 ? $"{VisibleRules.Count} of 1 rule" : $"{VisibleRules.Count} of {all.Count} rules";
    public bool Empty => VisibleRules.Count == 0;

    partial void OnSearchChanged(string value) => FilterList();
    partial void OnFilterChanged(string value) => FilterList();
    partial void OnSelectedChanged(RuleListItem? value)
    {
        if (!updatingList && value != null) Edit(value);
    }

    private void FilterList()
    {
        updatingList = true;
        var term = Search?.Trim() ?? "";
        VisibleRules = all.Where(r => (Filter == "All" || Filter == r.State)
            && $"{r.Rule.Name} {r.Category} {r.Condition}".Contains(term, StringComparison.OrdinalIgnoreCase)).ToList();
        Selected = VisibleRules.FirstOrDefault(r => r.Rule.Id == Editor.Original?.Id);
        OnPropertyChanged(nameof(CountLabel));
        OnPropertyChanged(nameof(Empty));
        updatingList = false;
    }

    private void ResetPreview()
    {
        Preview = [];
        CanApply = false;
        ConfirmDelete = false;
        Message = "";
    }

    private void Edit(RuleListItem? item)
    {
        ResetPreview();
        Editor = new(item?.Rule, Accounts);
        savedDraft = item == null || Editor.Category == null ? null : Editor.Draft();
        Editor.PropertyChanged += (_, _) => ResetPreview();
        CanDelete = item?.Matches == 0;
        Message = item?.Matches > 0 ? "Linked rules can be disabled. Existing categories stay unchanged." : "";
    }

    private async Task RunAsync(Func<Task> action)
    {
        if (Busy) return;
        Busy = true;
        try { await action(); }
        catch (Exception ex) when (ex is HttpRequestException or InvalidOperationException or OperationCanceledException
            or System.Text.Json.JsonException)
        {
            Message = ex is OperationCanceledException ? "Request timed out. Refresh before retrying." : ex.Message;
        }
        finally { Busy = false; }
    }

    [RelayCommand]
    public Task RefreshAsync() => RunAsync(() => LoadAsync(Editor.Original?.Id));

    private async Task LoadAsync(Guid? select)
    {
        var accounts = api.ListAccountsAsync(company);
        var rules = api.ListRulesAsync(company);
        var transactions = api.ListImportedTransactionsAsync(company);
        await Task.WhenAll(accounts, rules, transactions);
        Accounts = await accounts;
        var counts = (await transactions).Where(t => t.MatchedRuleId.HasValue).CountBy(t => t.MatchedRuleId!.Value)
            .ToDictionary();
        all = (await rules).OrderBy(r => r.Priority).ThenBy(r => r.Id).Select(r => new RuleListItem(r,
            Accounts.FirstOrDefault(a => a.Id == r.TargetAccountId)?.Name ?? "Unknown account",
            counts.GetValueOrDefault(r.Id))).ToList();
        FilterList();
        var item = VisibleRules.FirstOrDefault(r => r.Rule.Id == select) ?? VisibleRules.FirstOrDefault();
        Edit(item);
        Selected = item;
    }

    [RelayCommand]
    private void NewRule()
    {
        Selected = null;
        Edit(null);
    }

    [RelayCommand]
    private void Reset() => Edit(all.FirstOrDefault(r => r.Rule.Id == Editor.Original?.Id));

    [RelayCommand]
    public Task SaveAsync() => RunAsync(async () =>
    {
        var draft = Editor.Draft();
        var rule = Editor.Original == null
            ? await api.CreateCategorizationRuleAsync(company, draft)
            : await api.UpdateRuleAsync(company, Editor.Original.Id, draft);
        Search = "";
        Filter = "All";
        await LoadAsync(rule.Id);
        Message = rule.IsActive ? "Saved for future imports. Preview to apply to pending rows." : "Rule disabled.";
    });

    [RelayCommand]
    public Task PreviewMatchesAsync() => RunAsync(async () =>
    {
        ResetPreview();
        var draft = Editor.Draft();
        Preview = await api.PreviewRuleAsync(company, Editor.Original?.Id, draft);
        CanApply = Preview.Count > 0 && draft.IsActive && draft == savedDraft;
        Message = (Preview.Count == 1 ? "1 pending match." : $"{Preview.Count} pending matches.") + (Preview.Count == 0 || CanApply ? "" :
            draft.IsActive ? " Save and preview again to apply." : "Enable this rule before applying.");
    });

    [RelayCommand]
    public Task ApplyAsync() => RunAsync(async () =>
    {
        if (!CanApply || Editor.Original is not { } rule || Editor.Draft() != savedDraft) return;
        CanApply = false;
        var count = await api.ApplySavedRuleAsync(rule, Preview.Select(t => t.Id).ToArray());
        await refreshInbox();
        await LoadAsync(rule.Id);
        Message = $"Categorized {count}. Review the results in the inbox before posting.";
    });

    [RelayCommand]
    private void RequestDelete() => ConfirmDelete = true;

    [RelayCommand]
    private void CancelDelete() => ConfirmDelete = false;

    [RelayCommand]
    private Task DeleteAsync() => RunAsync(async () =>
    {
        if (!CanDelete || !ConfirmDelete || Editor.Original is not { } rule) return;
        await api.DeleteRuleAsync(company, rule.Id);
        await LoadAsync(null);
        Message = "Unused rule deleted.";
    });
}
