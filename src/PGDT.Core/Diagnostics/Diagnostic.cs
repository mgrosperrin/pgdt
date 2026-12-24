using PGDT.Core.Messages;
using PGDT.Core.Modeling;

namespace PGDT.Core.Diagnostics;

/// <summary>A finding, not yet worded: a formatter renders its message.</summary>
public sealed record Diagnostic : IComparable<Diagnostic>
{
    /// <summary>Creates a Diagnostic.</summary>
    /// <param name="descriptor">Its type.</param>
    /// <param name="location">Where it is, or <see langword="null"/>.</param>
    /// <param name="message">The catalog message whose id is the code of the descriptor.</param>
    public Diagnostic(DiagnosticDescriptor descriptor, SourceLocation? location, Message message)
    {
        ArgumentNullException.ThrowIfNull(descriptor);
        ArgumentNullException.ThrowIfNull(message);
        if (message.Id != descriptor.Code)
        {
            throw new ArgumentException($"The message of {descriptor.Code} cannot be {message.Id}.", nameof(message));
        }

        Descriptor = descriptor;
        Location = location;
        Message = message;
        Severity = descriptor.DefaultSeverity;
    }

    /// <summary>The type of Diagnostic.</summary>
    public DiagnosticDescriptor Descriptor { get; }

    /// <summary>Where it is, or <see langword="null"/>.</summary>
    public SourceLocation? Location { get; }

    /// <summary>What it says.</summary>
    public Message Message { get; }

    /// <summary>The severity, after the project's settings.</summary>
    public DiagnosticSeverity Severity { get; init; }

    /// <summary>The code.</summary>
    public string Code => Descriptor.Code;

    /// <summary>Orders by file, position, code, then content: the same findings always come in the same order.</summary>
    public int CompareTo(Diagnostic? other)
    {
        if (other is null)
        {
            return 1;
        }

        var order = string.CompareOrdinal(Location?.Path, other.Location?.Path);
        order = order != 0 ? order : Comparer<PGDT.Text.TextSpan?>.Default.Compare(Location?.Span, other.Location?.Span);
        order = order != 0 ? order : string.CompareOrdinal(Code, other.Code);
        order = order != 0 ? order : string.CompareOrdinal(Message.ToString(), other.Message.ToString());
        return order != 0 ? order : Severity.CompareTo(other.Severity);
    }

    /// <summary>Whether the left Diagnostic comes first.</summary>
    public static bool operator <(Diagnostic left, Diagnostic right) => left.CompareTo(right) < 0;

    /// <summary>Whether the left Diagnostic comes first, or is the same.</summary>
    public static bool operator <=(Diagnostic left, Diagnostic right) => left.CompareTo(right) <= 0;

    /// <summary>Whether the left Diagnostic comes last.</summary>
    public static bool operator >(Diagnostic left, Diagnostic right) => left.CompareTo(right) > 0;

    /// <summary>Whether the left Diagnostic comes last, or is the same.</summary>
    public static bool operator >=(Diagnostic left, Diagnostic right) => left.CompareTo(right) >= 0;

    /// <summary>For debugging and logs. Never show it to a user.</summary>
    public override string ToString() => $"{Location}: {Severity} {Message}";
}
