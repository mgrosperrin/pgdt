using System.Globalization;
using BenchmarkDotNet.Attributes;
using PGDT.Parsing;
using PGDT.Text;

namespace PGDT.Benchmarks;

/// <summary>What a large project costs to parse: 10,000 statements, one per file or 100 per file.</summary>
[MemoryDiagnoser]
public class ParsingBenchmarks
{
    private const int StatementCount = 10_000;

    private SourceText[] _files = [];
    private ParsedStatement _function = null!;

    [Params(1, 100)]
    public int StatementsPerFile { get; set; }

    [GlobalSetup]
    public void Setup()
    {
        _files = [.. Enumerable.Range(0, StatementCount).Select(CreateStatement).Chunk(StatementsPerFile)
            .Select(statements => SourceText.From(string.Join(";\n\n", statements)))];
        _function = PostgresSqlParser.Instance.ParseScript(SourceText.From(CreateStatement(2))).Statements[0];
    }

    [Benchmark(Baseline = true)]
    public int Parse() => _files.Sum(file => PostgresSqlParser.Instance.ParseScript(file).Statements.Count);

    [Benchmark]
    public int ParseInParallel() =>
        _files.AsParallel().Sum(file => PostgresSqlParser.Instance.ParseScript(file).Statements.Count);

    [Benchmark]
    public int Scan() => _files.Sum(file => PostgresSqlParser.Instance.Scan(file).Count);

    [Benchmark]
    public int Split() => _files.Sum(file => PostgresSqlParser.Instance.Split(file).Count);

    [Benchmark]
    public PlpgsqlParseResult ParseOnePlpgsqlBody() => PostgresSqlParser.Instance.ParsePlpgsql(_function);

    private static string CreateStatement(int index) => string.Create(CultureInfo.InvariantCulture, $"{(index % 4) switch
    {
        0 => $"""
            CREATE TABLE app.orders_{index} (
                id bigint GENERATED ALWAYS AS IDENTITY PRIMARY KEY,
                customer_id bigint NOT NULL REFERENCES app.customers (id) ON DELETE CASCADE,
                total numeric(12, 2) NOT NULL DEFAULT 0 CHECK (total >= 0),
                note text
            )
            """,
        1 => $"CREATE INDEX orders_{index}_ix ON app.orders_{index} (customer_id, lower(note)) WHERE total > 0",
        2 => $"""
            CREATE FUNCTION app.close_{index}(p_id bigint, p_status app.status) RETURNS app.status LANGUAGE plpgsql AS $$
            DECLARE
                v_status app.status;
            BEGIN
                SELECT status INTO v_status FROM app.orders WHERE id = p_id;
                IF v_status IS DISTINCT FROM p_status THEN
                    UPDATE app.orders SET status = p_status WHERE id = p_id;
                END IF;
                RETURN v_status;
            END
            $$
            """,
        _ => $"""
            CREATE VIEW app.totals_{index} AS
            SELECT c.name, sum(o.total) AS total FROM app.customers c JOIN app.orders o ON o.customer_id = c.id GROUP BY c.name
            """,
    }}");
}
