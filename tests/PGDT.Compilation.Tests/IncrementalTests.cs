using System.Diagnostics;
using System.Globalization;
using PGDT.Core.Modeling;
using PGDT.TestKit.ToyKinds;
using PGDT.Text;

namespace PGDT.Compilation.Tests;

/// <summary>A changed project gives what a new one would, and does little work for it.</summary>
[UnitTest]
public class IncrementalTests
{
    private static CancellationToken Token => TestContext.Current.CancellationToken;

    private static readonly string[] Texts =
    [
        "CREATE TABLE t (id serial, a int REFERENCES u)",
        "CREATE TABLE t (id int, b text); COMMENT ON TABLE t IS 'c'",
        "-- moved\n\nCREATE TABLE t (id serial, a int REFERENCES u)",
        "CREATE TABLE u (id int, f int CONSTRAINT t_a_fkey REFERENCES t)",
        "CREATE TABLE app.u (id int)",
        "CREATE TABLE t_id_seq (id int)",
        "CREATE VIEW v AS SELECT * FROM t; CREATE VIEW w AS SELECT * FROM v",
        "CREATE VIEW v AS SELECT * FROM w",
        "CREATE VIEW u AS SELECT f(1) FROM app.t",
        "CREATE FUNCTION f(a t) RETURNS int LANGUAGE sql AS 'SELECT * FROM u'",
        "CREATE FUNCTION f(a app.t) RETURNS u LANGUAGE sql AS 'SELECT f(1)'",
        "CREATE TABLE app.t (x int); COMMENT ON FUNCTION f(t) IS 'g'",
        "CREATE TRIGGER g AFTER INSERT ON v EXECUTE FUNCTION h(); COMMENT ON COLUMN t.id IS 'i'",
        "CREATE FUNCTION h() RETURNS trigger LANGUAGE sql AS ''; ALTER TABLE u OWNER TO o",
        "ALTER TABLE t ALTER COLUMN a SET STORAGE external; ALTER TABLE t OWNER TO p",
        "CREATE TABEL t; DROP VIEW v",
        "",
    ];

    [Fact]
    public void An_incremental_result_is_the_one_of_a_new_project()
    {
        var options = new Core.Options.ProjectOptions { SearchPath = ["public", "app"] };
        var empty = ProjectCompilation.Create(ToyProject.Kinds, options);
        Parallel.For(0, 40, seed =>
        {
            var random = new Random(seed);
            var compilation = empty;
            for (var step = 0; step < 40; step++)
            {
                var path = string.Create(CultureInfo.InvariantCulture, $"{random.Next(8)}.sql");
                var text = SourceText.From(Texts[random.Next(Texts.Length)]);
                compilation = !compilation.Paths.Contains(path) ? compilation.WithAddedFile(path, text)
                    : random.Next(4) == 0 ? compilation.WithRemovedFile(path)
                    : compilation.WithChangedFile(path, text);
                if (random.Next(3) == 0)
                {
                    // Someone types faster than the compiler.
                    continue;
                }

                var actual = compilation.GetResult(Token);
                var expected = empty.WithAddedFiles(compilation.Paths.Select(name => KeyValuePair.Create(name, compilation.GetText(name)!))).GetResult(Token);

                actual.Diagnostics.Should().Equal(expected.Diagnostics);
                Describe(actual).Should().Be(Describe(expected));
            }
        });

        // Places are not part of the equality of a Model.
        static string Describe(CompilationResult result) => string.Join('\n',
            result.Model.Elements.SelectMany(element => element.SelfAndDescendants()).Select(element => $"{element.Id} {element.Origin}")
                .Concat(result.Model.Dependencies.Dependencies.Select(dependency => $"{dependency} {dependency.Location}"))
                .Append(System.Text.Encoding.UTF8.GetString(ModelJson.Serialize(result.Model)))
                .Concat(result.CreationOrder.Order.Select(id => id.ToString())));
    }

    [Fact]
    public void Only_what_a_change_touches_is_done_again()
    {
        var first = ToyProject.Start(new(), "CREATE TABLE a (x int)", "CREATE VIEW b AS SELECT * FROM a", "CREATE VIEW c AS SELECT * FROM b", "CREATE TABLE d (x int)");
        first.GetResult(Token).Resolved.NewCount.Should().Be(4);

        var same = first.WithChangedFile("4.sql", SourceText.From("CREATE TABLE d (y int)"));
        same.GetResult(Token).Resolved.NewCount.Should().Be(1, "nothing uses d");
        same.GetFile("1.sql").Should().BeSameAs(first.GetFile("1.sql"));
        same.GetResult(Token).Should().BeSameAs(same.GetResult(Token));

        var renamed = same.WithChangedFile("1.sql", SourceText.From("CREATE TABLE z (x int)")).GetResult(Token);
        renamed.Resolved.NewCount.Should().Be(2, "b does not find a any more, and c still finds b");
        renamed.Diagnostics.Should().ContainSingle();

        var hidden = same.WithAddedFile("5.sql", SourceText.From("CREATE VIEW pg_catalog.a AS SELECT 1")).GetResult(Token);
        hidden.Resolved.NewCount.Should().Be(2, "b now finds another a");
        hidden.Model.Dependencies.DependenciesOf(new(ToyViewKind.KindId, new("public", "b"))).Should().ContainSingle()
            .Which.DependsOn.Name.ToString().Should().Be("pg_catalog.a");
    }

    [Fact]
    public void Files_are_known_by_their_path()
    {
        var compilation = ToyProject.Start(new(), "CREATE TABLE a (x int)");

        compilation.GetText("1.sql")!.Text.Should().Be("CREATE TABLE a (x int)");
        compilation.GetText("2.sql").Should().BeNull();
        compilation.Invoking(it => it.WithAddedFile("1.sql", SourceText.From(""))).Should().Throw<ArgumentException>();
        compilation.Invoking(it => it.WithChangedFile("2.sql", SourceText.From(""))).Should().Throw<ArgumentException>();
        compilation.Invoking(it => it.WithRemovedFile("2.sql")).Should().Throw<ArgumentException>();
        compilation.WithRemovedFile("1.sql").GetResult(Token).Model.Should().Be(Model.Empty);
    }

    [Fact]
    public async Task A_result_can_be_asked_by_several_threads_and_given_up()
    {
        var compilation = ToyProject.Start(new(), [.. Enumerable.Range(0, 200).Select(number =>
            string.Create(CultureInfo.InvariantCulture, $"CREATE TABLE t{number} (x int)"))]);
        compilation.Invoking(it => it.GetResult(new CancellationToken(canceled: true))).Should().Throw<OperationCanceledException>();

        var results = await Task.WhenAll(Enumerable.Range(0, 8).Select(_ => Task.Run(() => compilation.GetResult(Token))));

        results.Distinct().Should().ContainSingle().Which.Model.Elements.Should().HaveCount(200);
    }

    [Fact]
    public void A_large_project_stays_fast_to_edit()
    {
        const int Tables = 2_000; // 10,000 elements with the columns and the keys
        var compilation = ToyProject.Start(new(), [.. Enumerable.Range(0, Tables).Select(number => string.Create(
            CultureInfo.InvariantCulture,
            $"CREATE TABLE t{number} (id int, a text, b text, next int REFERENCES t{Math.Max(number - 1, 0)}); COMMENT ON COLUMN t{number}.a IS 'a'"))]);
        compilation.GetResult(Token).Diagnostics.Should().BeEmpty();

        // Other programs may use the processor: the budget is kept when one attempt keeps it.
        var attempts = Enumerable.Range(0, 10).Select(attempt =>
        {
            var watch = Stopwatch.StartNew();
            compilation = compilation.WithChangedFile("1000.sql", SourceText.From(string.Create(
                CultureInfo.InvariantCulture, $"CREATE TABLE t999 (id int, c{attempt} text)")));
            compilation.GetResult(Token).Resolved.NewCount.Should().Be(1);
            return watch.ElapsedMilliseconds;
        }).ToArray();

        attempts.Min().Should().BeLessThan(1_000, $"attempts took {string.Join(", ", attempts)} ms");
        TestContext.Current.TestOutputHelper?.WriteLine(string.Join(", ", attempts));
    }
}
