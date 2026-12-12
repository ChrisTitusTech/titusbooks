namespace FinancialApp.Core.Categorization;

// Inbox keys include a length-prefixed source because both the source and merchant may contain pipes.
public sealed record MerchantScope(Guid Account, string Currency, string Direction, string Kind,
    string Source, string Merchant, string Prefix)
{
    public static MerchantScope Parse(string key)
    {
        var parts = key.Split('|', 5);
        if (parts.Length == 5 && Guid.TryParse(parts[0], out var account)
            && parts[4].IndexOf(':') is var colon && colon > 0
            && int.TryParse(parts[4][..colon], out var length) && length >= 0 && length < parts[4].Length - colon - 1)
        {
            var separator = colon + 1 + length;
            if (parts[4][separator] == '|')
            {
                var merchant = parts[4][(separator + 1)..];
                return new(account, parts[1], parts[2] == "-1" ? "Money out" : "Money in", parts[3],
                    parts[4].Substring(colon + 1, length), merchant, key[..^merchant.Length]);
            }
        }
        throw new InvalidOperationException("This merchant rule has an invalid source. Refresh the rule list.");
    }
}
