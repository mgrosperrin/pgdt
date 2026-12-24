using System.Collections.Immutable;
using PGDT.Core.Modeling;

namespace PGDT.Core.Messages;

/// <summary>
/// A text for a person, before its wording is chosen: the id of a catalog entry and its arguments (ADR 0010).
/// </summary>
/// <remarks>
/// Do not create one directly: call the method that is generated for each entry of a <c>*Messages.resx</c> catalog.
/// <see cref="IMessageCatalog"/> gives the wording, and only an entry point asks for it.
/// </remarks>
public sealed class Message : IEquatable<Message>
{
    /// <summary>For generated code only.</summary>
    public Message(string id, params ImmutableArray<MessageArgument> arguments)
    {
        ArgumentException.ThrowIfNullOrEmpty(id);
        Id = id;
        Arguments = arguments.IsDefault ? [] : arguments;
    }

    /// <summary>The id of the catalog entry. It is stable: JSON outputs contain it.</summary>
    public string Id { get; }

    /// <summary>The arguments, in the order of the neutral wording.</summary>
    public ImmutableArray<MessageArgument> Arguments { get; }

    /// <inheritdoc />
    public bool Equals(Message? other) => ReferenceEquals(this, other)
        || (other is not null && Id == other.Id && Arguments.AsSpan().SequenceEqual(other.Arguments.AsSpan()));

    /// <inheritdoc />
    public override bool Equals(object? obj) => Equals(obj as Message);

    /// <inheritdoc />
    public override int GetHashCode() => Arguments.Aggregate(Id.GetHashCode(StringComparison.Ordinal), HashCode.Combine);

    /// <summary>The id and the arguments, for debugging and logs. Never show it to a user.</summary>
    public override string ToString() =>
        $"{Id}({string.Join(", ", Arguments.Select(argument => $"{argument.Name}: {argument.Value}"))})";
}

/// <summary>A named argument of a <see cref="Message"/>.</summary>
public readonly record struct MessageArgument(string Name, MessageValue Value);

/// <summary>
/// The value of an argument: a text that is never translated (a name, a piece of SQL), a number, a name, a place in a
/// file, or another message.
/// </summary>
public sealed class MessageValue : IEquatable<MessageValue>
{
    private readonly object _value;

    private MessageValue(object value) => _value = value;

    /// <summary>The nested message, or <see langword="null"/>.</summary>
    public Message? Message => _value as Message;

    /// <summary>The number, or <see langword="null"/>.</summary>
    public long? Number => _value as long?;

    /// <summary>A text that is never translated.</summary>
    public static implicit operator MessageValue(string value) => new(value ?? "");

    /// <summary>A number.</summary>
    public static implicit operator MessageValue(long value) => new(value);

    /// <summary>A name.</summary>
    public static implicit operator MessageValue(QualifiedName value) => new(value);

    /// <summary>An element: shows its name, without its kind.</summary>
    public static implicit operator MessageValue(ElementId value) => new(value);

    /// <summary>A place in a file.</summary>
    public static implicit operator MessageValue(SourceLocation value) => new(value);

    /// <summary>A message inside another one, such as the display name of an element kind.</summary>
    public static implicit operator MessageValue(Message value) => new(value);

    /// <inheritdoc />
    public bool Equals(MessageValue? other) => other is not null && _value.Equals(other._value);

    /// <inheritdoc />
    public override bool Equals(object? obj) => Equals(obj as MessageValue);

    /// <inheritdoc />
    public override int GetHashCode() => _value.GetHashCode();

    /// <summary>The value as text, the same in every culture.</summary>
    public override string ToString() => _value switch
    {
        long number => number.ToString(System.Globalization.CultureInfo.InvariantCulture),
        ElementId id => id.ToDisplay(),
        _ => _value.ToString() ?? "",
    };
}
