using PGDT.Core.Modeling;
using PGDT.Core.Refactoring;

namespace PGDT.TestKit;

/// <summary>Refactorlogs for tests.</summary>
public static class Renames
{
    private static readonly DateTimeOffset Start = new(2026, 1, 1, 0, 0, 0, TimeSpan.Zero);

    /// <summary>A log with operations in the given order. Each uses the names that the ones before leave.</summary>
    public static Refactorlog Log(params IEnumerable<(ElementId From, ElementId To)> renames) => Refactorlog.Create(renames.Select((rename, index) =>
        new RefactorOperation(new(index, 0, 0, new byte[8]), Start.AddMinutes(index), RefactorOperation.KindOf(rename.From, rename.To)!.Value, rename.From, rename.To)));

    /// <summary>A log from the text form of ids, such as <c>table:app.a</c> and <c>table:app.b</c>.</summary>
    public static Refactorlog Log(params IEnumerable<(string From, string To)> renames) => Log(renames.Select(rename => (ElementId.Parse(rename.From), ElementId.Parse(rename.To))));
}
