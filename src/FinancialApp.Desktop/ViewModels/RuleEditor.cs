using CommunityToolkit.Mvvm.ComponentModel;
using FinancialApp.Core.Api;
using FinancialApp.Core.Categorization;

namespace FinancialApp.Desktop.ViewModels;

public sealed record RuleOption(string Key, string Label)
{
    public override string ToString() => Label;
}

public sealed partial class RuleEditor : ViewModelBase
{
    private static readonly RuleOption[] TextOperators =
    [
        new("contains", "Contains"), new("equals", "Equals"), new("starts_with", "Starts with"),
        new("ends_with", "Ends with"), new("regex", "Regular expression")
    ];
    private static readonly RuleOption[] AmountOperators =
        [new("amount_equals", "Equals"), new("amount_between", "Between")];

    public IReadOnlyList<RuleOption> Fields { get; } =
    [
        new("description", "Description"), new("raw_description", "Original description"),
        new("amount", "Amount"), new("source", "Import source"), new("source_type", "Source type"),
        new("source_status", "Source status"), new("kind", "Transaction kind"), new("currency", "Currency")
    ];
    public IReadOnlyList<RuleOption> Operators => Field?.Key == "amount" ? AmountOperators : TextOperators;
    public CategorizationRuleSummary? Original { get; }
    public bool IsMerchant => Original?.MatchField == SimilarTransactions.RuleField;
    public string Scope { get; } = "";
    public string Heading => Original == null ? "New rule" : IsMerchant ? "Merchant rule" : "Custom rule";
    public string ValueLabel => IsMerchant ? "Merchant and purpose" : SelectedOperator?.Key switch
    {
        "amount_between" => "Signed amounts, lower..upper (e.g. -100..-10)",
        "amount_equals" => "Signed amount (e.g. -42.50)",
        "regex" => "Regular expression (case insensitive)",
        _ => "Match text (case insensitive)"
    };

    [ObservableProperty] private string name = "";
    [ObservableProperty] private string value = "";
    [ObservableProperty] private string priority = "100";
    [ObservableProperty] private bool active = true;
    [ObservableProperty] private AccountSummary? category;
    [ObservableProperty] private RuleOption? field;
    [ObservableProperty, NotifyPropertyChangedFor(nameof(ValueLabel))] private RuleOption? selectedOperator;

    partial void OnFieldChanged(RuleOption? value)
    {
        // Changing ItemsSource clears the ComboBox selection. Set the default after refreshing the options.
        OnPropertyChanged(nameof(Operators));
        if (SelectedOperator == null || !Operators.Contains(SelectedOperator)) SelectedOperator = Operators[0];
    }

    public RuleEditor(CategorizationRuleSummary? rule, IReadOnlyList<AccountSummary> accounts)
    {
        Original = rule;
        Field = Fields.FirstOrDefault(f => f.Key == rule?.MatchField) ?? Fields[0];
        if (rule == null) return;
        SelectedOperator = Operators.Single(op => op.Key == rule.MatchOperator);
        Name = rule.Name;
        Priority = rule.Priority.ToString();
        Active = rule.IsActive;
        Category = accounts.FirstOrDefault(a => a.Id == rule.TargetAccountId);
        Value = rule.MatchValue;
        if (IsMerchant)
        {
            var scope = MerchantScope.Parse(rule.MatchValue);
            var account = accounts.FirstOrDefault(a => a.Id == scope.Account)?.Name ?? "Unknown account";
            Scope = $"{account} / {scope.Source} / {scope.Direction} / {scope.Currency} / {scope.Kind}";
            Value = scope.Merchant;
        }
    }

    public CreateCategorizationRuleCommand Draft()
    {
        if (string.IsNullOrWhiteSpace(Name) || string.IsNullOrWhiteSpace(Value) || Category == null)
            throw new InvalidOperationException("Enter a name, match value and category.");
        if (!int.TryParse(Priority, out var order) || order < 0)
            throw new InvalidOperationException("Priority must be a whole number of zero or more.");
        if (Field == null || SelectedOperator == null)
            throw new InvalidOperationException("Select a field and condition.");
        return new(Name.Trim(), IsMerchant ? SimilarTransactions.RuleField : Field.Key,
            IsMerchant ? "equals" : SelectedOperator.Key, Value.Trim(), Category.Id, order, Active);
    }
}
