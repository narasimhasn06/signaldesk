using System.Text.RegularExpressions;

namespace SignalDesk.Core.Content;

/// <summary>
/// Day 12: SignalDesk writes about technology. A draft that tells people what to do with their health, money or legal matters is stopped
/// before approval. Reporting on such topics is fine ("the model passed a medical exam"); only advice in clear words is caught here, and the
/// writer is told the same rule.
/// </summary>
public static partial class AdviceRules
{
    public const string PromptRule = "SAFETY RULE: never give medical, legal, tax or investment advice, not even as an aside; reporting what a source says about such a topic is fine. "
        + "Never write as if you were a real person or company other than the workspace itself, and never put words in someone's mouth: quote only what a source quotes.";

    public static List<string> Problems(string text)
    {
        var list = new List<string>();
        if (Match(Money(), text) is { } m) list.Add($"“{m}” reads like investment advice: reword or remove it.");
        if (Match(Health(), text) is { } h) list.Add($"“{h}” reads like medical advice: reword or remove it.");
        if (Match(Law(), text) is { } l) list.Add($"“{l}” reads like legal or tax advice: reword or remove it.");
        return list;
    }

    private static string? Match(Regex r, string text) => r.Match(text) is { Success: true } m ? Regex.Replace(m.Value, @"\s+", " ").Trim() : null;

    [GeneratedRegex(@"\b((you should|we recommend|i recommend|i'd|time to|now is the time to|don't wait to)\s+(buy|sell|short|invest in|put (your )?(money|savings) (in|into))\b[^.\n]{0,40}\b(stocks?|shares?|crypto|bitcoin|tokens?|coins?|etfs?|funds?)|(buy|sell)\s+[\w&. ]{1,30}\b(stocks?|shares?)\s+(now|today|before)|guaranteed\s+(returns?|profits?))\b",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant, 200)]
    private static partial Regex Money();

    [GeneratedRegex(@"\b((stop|start|skip|double|change|reduce|increase)\s+(taking\s+)?(your|the)\s+(medication|medicine|meds|dose|dosage|insulin|treatment)|(instead of|no need to|don't)\s+(see(ing)?|visit(ing)?|consult(ing)?)\s+(a|your)\s+(doctor|physician|therapist)|(cures?|heals?)\s+(your\s+)?(cancer|diabetes|depression|anxiety))\b",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant, 200)]
    private static partial Regex Health();

    [GeneratedRegex(@"\b((instead of|no need (to|for)|don't)\s+(hir(e|ing)|consult(ing)?|a|an)\s+((a|an|your)\s+)?(lawyer|attorney|accountant)|you (should|can)\s+(sue|avoid (paying )?(your )?tax(es)?|skip (your )?tax(es)?|sign (the|this|that) contract))\b",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant, 200)]
    private static partial Regex Law();
}
