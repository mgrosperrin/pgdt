using System.Collections;
using System.Collections.Immutable;
using System.Globalization;
using Google.Protobuf;
using PGDT.Core.Modeling;
using PGDT.Elements.Constraints;
using PGDT.Parsing;
using PGDT.Text;

namespace PGDT.Elements.Expressions;

/// <summary>
/// Where the parts of an expression or of a query are in the script. The Model has a text that PGDT writes again, so its own
/// places mean nothing to a person. A binder records the places of the nodes in the script, in the order of the tree. A
/// resolver reads the text of the Model as a tree, which has the same nodes in the same order.
/// </summary>
/// <remarks>
/// Everything is counted from the name of the element, so that a change above it changes nothing. A resolver must take the
/// places (<see cref="Take"/>): the Model never has them.
/// </remarks>
internal sealed class ScriptPlaces
{
    /// <summary>The places, for each expression of the element.</summary>
    public static readonly ElementProperty<ImmutableSortedDictionary<string, PropertyValue>> Property =
        ElementProperty.Map("places", ConstraintMessages.ConstraintPropertyExpression(), PropertyComparison.NotCompared);

    private readonly ImmutableSortedDictionary<string, PropertyValue> _parts;
    private readonly SourceLocation? _name;

    private ScriptPlaces(ImmutableSortedDictionary<string, PropertyValue> parts, SourceLocation? name) => (_parts, _name) = (parts, name);

    /// <summary>Records the places of an expression.</summary>
    /// <param name="element">The element, with its place.</param>
    /// <param name="part">Which expression of the element it is.</param>
    /// <param name="expression">The expression, as the parser gives it; nothing is recorded without one.</param>
    /// <param name="statement">The statement that has it.</param>
    public static void Record(ElementBuilder element, string part, IMessage? expression, ParsedStatement statement)
    {
        if (expression is null || element.Origin is not { } name)
        {
            return;
        }

        var source = statement.Script.Source;
        var places = LocationsIn(expression).Select(location => location >= 0 && (statement.GetNameSpan(location) ?? statement.GetTokenSpan(location)) is { } span ? Write(span) : "");
        element.Set(Property, element.Get(Property).SetItem(part, new PropertyValue.Text(string.Join(' ', places))));

        string Write(TextSpan span)
        {
            var (start, end) = (source.GetLinePosition(span.Start), source.GetLinePosition(span.End));
            return string.Create(CultureInfo.InvariantCulture, $"{span.Start - name.Span.Start}:{span.Length}:{start.Line - name.Lines.Start.Line}:{start.Character}:{end.Line - start.Line}:{end.Character}");
        }
    }

    /// <summary>Reads the places of an element, and removes them from it.</summary>
    public static ScriptPlaces Take(ElementBuilder element)
    {
        var parts = element.Get(Property);
        Forget(element);
        return new(parts, element.Origin);
    }

    /// <summary>Removes the places of an element, such as those of a copy, which is somewhere else.</summary>
    public static void Forget(ElementBuilder element)
    {
        if (!element.Get(Property).IsEmpty)
        {
            element.Set(Property, element.Get(Property).Clear());
        }
    }

    /// <summary>What tells the place in the script of a node of the text of the Model.</summary>
    /// <param name="part">Which expression of the element it is.</param>
    /// <param name="read">Reads the text again: the resolver changes its own tree. Only a problem needs it.</param>
    /// <returns>For the location of a node, its place, or <see langword="null"/> when it is not known.</returns>
    public Func<int, SourceLocation?> Of(string part, Func<IMessage?> read)
    {
        if (_name is null || _parts.GetValueOrDefault(part) is not PropertyValue.Text { Value: var recorded })
        {
            return _ => null;
        }

        var places = new Lazy<Dictionary<int, string>>(() =>
        {
            var result = new Dictionary<int, string>();
            var written = recorded.Split(' ');
            if (read() is { } tree && LocationsIn(tree).ToList() is var locations && locations.Count == written.Length)
            {
                foreach (var (location, place) in locations.Zip(written).Where(pair => pair.First >= 0 && pair.Second.Length > 0))
                {
                    // The text of the Model has fewer parentheses, so a column can start where its expression does: the inner node is right.
                    result[location] = place;
                }
            }

            return result;
        });
        return location => location >= 0 && places.Value.TryGetValue(location, out var place) ? Read(place) : null;
    }

    /// <summary>The location of a node, or a negative number when it has none.</summary>
    public static int LocationOf(IMessage? node) => node?.Descriptor.FindFieldByName("location")?.Accessor.GetValue(node) is int location ? location : -1;

    private SourceLocation Read(string place)
    {
        var numbers = Array.ConvertAll(place.Split(':'), text => int.Parse(text, NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture));
        var line = _name!.Lines.Start.Line + numbers[2];
        return new(_name.Path, new(_name.Span.Start + numbers[0], numbers[1]), new(new(line, numbers[3]), new(line + numbers[4], numbers[5])));
    }

    /// <summary>The location of each node that can have one, always in the same order.</summary>
    private static IEnumerable<int> LocationsIn(IMessage tree)
    {
        var next = new Stack<IMessage>([tree]);
        while (next.TryPop(out var node))
        {
            foreach (var field in node.Descriptor.Fields.InFieldNumberOrder())
            {
                switch (field.Accessor.GetValue(node))
                {
                    case int location when field.Name == "location":
                        yield return location;
                        break;
                    case IMessage child:
                        next.Push(child);
                        break;
                    case IList list:
                        foreach (var item in list.OfType<IMessage>())
                        {
                            next.Push(item);
                        }

                        break;
                }
            }
        }
    }
}
