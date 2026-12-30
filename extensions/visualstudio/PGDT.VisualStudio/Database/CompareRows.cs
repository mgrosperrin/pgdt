using System.Text.RegularExpressions;

namespace PGDT.VisualStudio.Database;

/// <summary>What the list of a comparison shows of a Difference.</summary>
internal sealed class CompareItem : Observable
{
    // These have no schema, whatever their name has.
    private static readonly string[] WithoutSchema = ["schema", "extension", "event-trigger", "role"];

    private readonly Action<CompareItem, bool> _select;
    private bool _isSelected;

    /// <param name="difference">What it is about.</param>
    /// <param name="known">What else PGDT knows of an element: what its deployment does, and what could not be compared.</param>
    /// <param name="isSelected">Whether a deployment has it.</param>
    /// <param name="select">Hears when a person changes that.</param>
    public CompareItem(Difference difference, ILookup<string, Risk> known, bool isSelected, Action<CompareItem, bool> select)
    {
        (Difference, _isSelected, _select) = (difference, isSelected, select);
        var separator = difference.Element.IndexOf(':');
        (Kind, Name) = (difference.Element.Substring(0, separator), difference.Element.Substring(separator + 1));
        if (!WithoutSchema.Contains(Kind) && Regex.Match(Name, "^(?:\"((?:[^\"]|\"\")*)\"|([^\".(]+))\\.") is { Success: true } schema)
        {
            Schema = schema.Groups[1].Success ? schema.Groups[1].Value.Replace("\"\"", "\"") : schema.Groups[2].Value;
            Name = Name.Substring(schema.Length);
        }

        Risks = [.. RisksOf(difference, known)];
        Details = [.. DetailsOf(difference, "")];
    }

    public Difference Difference { get; }

    /// <summary>The id of the kind of element, such as table.</summary>
    public string Kind { get; }

    /// <summary>Empty for what is in no schema.</summary>
    public string Schema { get; } = "";

    public string Name { get; }

    public string Action => Texts.Get("Action_" + Difference.Kind);

    /// <summary>The changes of its parts, one per line.</summary>
    public IReadOnlyList<string> Details { get; }

    public IReadOnlyList<Risk> Risks { get; }

    /// <summary>The names of its risks, such as "Destroys data".</summary>
    public string RiskNames => string.Join(", ", Risks.Select(risk => Texts.Find("Risk_" + risk.Kind) ?? risk.Kind).Distinct());

    /// <summary>Its risks in the list.</summary>
    public string RiskText => Risks.Count > 0 ? "⚠ " + RiskNames : "";

    /// <summary>What a screen reader says.</summary>
    public string AutomationName => string.Join(", ", new[] { Action, Name, RiskNames, (IsSelected ? Texts.Get("IsSelected") : Texts.Get("IsNotSelected")) }.Where(text => text != ""));

    /// <summary>What the mouse shows.</summary>
    public string Description => string.Join(Environment.NewLine, new[] { Difference.Message }.Concat(Details).Concat(Risks.Select(risk => $"⚠ {risk.Message}")).Distinct());

    public bool IsSelected
    {
        get => _isSelected;
        set
        {
            if (_isSelected != value)
            {
                _isSelected = value;
                Changed();
                _select(this, value);
            }
        }
    }

    private static IEnumerable<Risk> RisksOf(Difference difference, ILookup<string, Risk> known) =>
        difference.Risks.Concat(known[difference.Element]).Concat(difference.Children.SelectMany(child => RisksOf(child, known)));

    private static IEnumerable<string> DetailsOf(Difference difference, string margin) =>
        difference.Properties.Select(property => margin + property.Message).Concat(difference.Children.SelectMany(child => new[] { margin + child.Message }.Concat(DetailsOf(child, margin + "  "))));
}

/// <summary>The Differences of a kind of element in a schema.</summary>
internal sealed class CompareGroup(string kind, string schema, IReadOnlyList<CompareItem> items, Action<CompareGroup, bool> select) : Observable
{
    public string Key { get; } = kind + " " + schema;

    /// <summary>The id of the kind.</summary>
    public string Kind => kind;

    /// <summary>The name of the kind for people. One that a newer pgdt has keeps its id.</summary>
    public string Title => (Texts.Find("Kind_" + kind) ?? kind) + (schema == "" ? "" : " · " + schema) + $" ({items.Count})";

    /// <summary>What a screen reader says.</summary>
    public string AutomationName => Title + ", " + IsSelected switch { true => Texts.Get("IsSelected"), false => Texts.Get("IsNotSelected"), null => Texts.Get("IsPartlySelected") };

    public IReadOnlyList<CompareItem> Items => items;

    public bool IsExpanded { get; set; } = true;

    /// <summary>Whether all are selected, or nothing when only some are.</summary>
    public bool? IsSelected
    {
        get => items.All(item => item.IsSelected) ? true : items.Any(item => item.IsSelected) ? null : false;
        set => select(this, value == true);
    }

    public void Refresh() => Changed();

    /// <summary>The groups of the Differences that a person wants to see.</summary>
    /// <param name="items">All the Differences.</param>
    /// <param name="search">Words that must all be there.</param>
    /// <param name="actions">The ids of the actions to show.</param>
    /// <param name="onlyRisks">Whether to hide those without a risk.</param>
    /// <param name="select">Hears when a person selects a whole group, or nothing of it.</param>
    public static IReadOnlyList<CompareGroup> Of(IEnumerable<CompareItem> items, string search, ICollection<string> actions, bool onlyRisks, Action<CompareGroup, bool> select)
    {
        var words = search.Split([' '], StringSplitOptions.RemoveEmptyEntries);
        return [.. items
            .Where(item => actions.Contains(item.Difference.Kind) && (!onlyRisks || item.Risks.Count > 0))
            .Where(item => words.All(word => $"{item.Kind} {item.Schema}.{item.Name} {item.Difference.Message}".IndexOf(word, StringComparison.OrdinalIgnoreCase) >= 0))
            .GroupBy(item => (item.Kind, item.Schema))
            .OrderBy(group => group.Key.Kind, StringComparer.Ordinal).ThenBy(group => group.Key.Schema, StringComparer.Ordinal)
            .Select(group => new CompareGroup(group.Key.Kind, group.Key.Schema, [.. group], select))];
    }
}
