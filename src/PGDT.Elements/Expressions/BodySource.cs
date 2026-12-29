using System.Collections.Immutable;
using PGDT.Core.Modeling;

namespace PGDT.Elements.Expressions;

/// <summary>How the text of a function differs from the other scripts of its project.</summary>
/// <param name="SearchPath">Where the names without a schema are while the function runs.</param>
/// <param name="Locate">The place of a node of the text in the script; nothing when it is not known.</param>
internal sealed record BodySource(ImmutableArray<string> SearchPath, Func<int, SourceLocation?> Locate);
