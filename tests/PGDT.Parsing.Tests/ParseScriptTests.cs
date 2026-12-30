using System.Globalization;
using PGDT.Text;
using PgSqlParser;

namespace PGDT.Parsing.Tests;

[UnitTest]
public class ParseScriptTests
{
    private static readonly PostgresSqlParser Sql = PostgresSqlParser.Instance;

    [Fact]
    public void Statement_spans_leave_out_comments_spaces_and_semicolons()
    {
        var script = Parse("-- é\r\n/* 😀 */ CREATE TABLE a (x int) /* in */ ; ;\r\n\r\nSELECT 1 -- fin\r\n");

        script.Errors.Should().BeEmpty();
        script.Statements.Select(statement => statement.Text).Should().Equal("CREATE TABLE a (x int)", "SELECT 1");
        script.Source.GetLinePosition(script.Statements[1].Span.Start).Should().Be(new LinePosition(3, 0));
    }

    [Fact]
    public void Node_locations_become_spans_in_the_script()
    {
        var script = Parse("SELECT 'é😀';\r\nCREATE TABLE \"é\" . orders (\r\n  \"Prénom\" app . email\r\n);");

        var statement = script.Statements[1];
        var table = (CreateStmt)statement.Statement;
        var column = table.TableElts[0].ColumnDef;

        Text(statement.GetTokenSpan(table.Relation.Location)).Should().Be("\"é\"");
        Text(statement.GetNameSpan(table.Relation.Location)).Should().Be("\"é\" . orders");
        Text(statement.GetNameSpan(column.Location)).Should().Be("\"Prénom\"");
        Text(statement.GetNameSpan(column.TypeName.Location)).Should().Be("app . email");
        script.Source.GetLinePosition(statement.GetTokenSpan(column.Location)!.Value.Start)
            .Should().Be(new LinePosition(2, 2));
        statement.GetTokenSpan(-1).Should().BeNull();

        string Text(TextSpan? span) => script.Source.GetText(span!.Value);
    }

    [Fact]
    public void An_error_in_a_statement_does_not_hide_the_others()
    {
        var script = Parse("""
            CREATE TABLE "é" (id int);
            CREATE TABL b (id int);
            CREATE FUNCTION f() RETURNS int LANGUAGE sql BEGIN ATOMIC SELECT 1; SELECT 2; END;
            CREATE TABLE d (id int,, x int);
            CREATE TABLE "ê" (id app.t);
            """);

        script.Statements.Select(statement => script.Source.GetLinePosition(statement.Span.Start).Line).Should().Equal(0, 2, 4);
        script.Errors.Select(error => $"{script.Source.GetLinePosition(error.Span.Start)} {script.Source.GetText(error.Span)}")
            .Should().Equal("1:7 TABL", "3:23 ,");

        // Locations stay right in statements that were parsed on their own.
        var last = script.Statements[2];
        var column = ((CreateStmt)last.Statement).TableElts[0].ColumnDef;
        script.Source.GetText(last.GetNameSpan(column.TypeName.Location)!.Value).Should().Be("app.t");
    }

    [Fact]
    public void Statements_after_an_error_are_never_lost()
    {
        Remaining(string.Concat(Enumerable.Repeat("SELECT 1x;\n", 200))).Should().Be(200);
        Remaining("SELECT E'abc \\u12 def; x';").Should().Be(1);
        Remaining("CREATE TABLE a (x int;").Should().Be(1);
        Remaining("CREATE TABL a (x int)); CREATE FUNCTION f() RETURNS int BEGIN ATOMIC SELECT 1 AS end; SELECT t.case FROM t; END;")
            .Should().Be(1);

        Remaining("CREATE FUNCTION f() RETURNS int LANGUAGE sql BEGIN ATOMIC SELECT 1 END;").Should().Be(1);

        static int Remaining(string before)
        {
            var script = Parse(before + " CREATE TABLE ok (a int); SELECT 'y';");
            script.Statements.TakeLast(2).Select(statement => statement.Text).Should().Equal("CREATE TABLE ok (a int)", "SELECT 'y'");
            return script.Errors.Count;
        }
    }

    [Theory]
    [InlineData("SELECT 1;\r\n-- é😀\r\nCREATE TABLE é (x int,,);", 2, 22, ",")]
    [InlineData("SELECT\n  (1", 1, 4, "")]
    [InlineData("SELECT 'é", 0, 7, "'é")]
    [InlineData("\\connect other", 0, 0, "\\")]
    [InlineData("SELECT 1;\nSELECT 2\0;", 1, 8, "\0")]
    public void Errors_point_at_the_offending_token(string sql, int line, int character, string token)
    {
        var script = Parse(sql);

        var error = script.Errors.Should().ContainSingle().Subject;
        script.Source.GetLinePosition(error.Span.Start).Should().Be(new LinePosition(line, character));
        script.Source.GetText(error.Span).Should().Be(token);
    }

    [Fact]
    public void Each_kind_of_error_is_told_apart()
    {
        Parse("SELECT FROM WHERE").Errors[0].Kind.Should().Be(SqlSyntaxErrorKind.Syntax);
        Parse("SELECT \0").Errors[0].Kind.Should().Be(SqlSyntaxErrorKind.NulCharacter);
        Parse($"SELECT {new string('(', 20_000)}1{new string(')', 20_000)}").Errors[0].Kind
            .Should().Be(SqlSyntaxErrorKind.TooComplex);
        Parse("SELECT " + string.Join(" || ", Enumerable.Repeat("a", 5_000))).Errors[0].Kind
            .Should().Be(SqlSyntaxErrorKind.TooComplex);
    }

    [Theory]
    [InlineData("")]
    [InlineData(" \r\n ")]
    [InlineData("-- only a comment")]
    [InlineData("; ;/* a; */;")]
    public void A_script_without_statements_is_valid(string sql)
    {
        var script = Parse(sql);

        script.Statements.Should().BeEmpty();
        script.Errors.Should().BeEmpty();
        Sql.Split(script.Source).Should().BeEmpty();
    }

    [Theory]
    [InlineData("SELECT ';'; SELECT $a$;$a$; SELECT \";\"; SELECT 1 /* ; */", 4)]
    [InlineData("CREATE RULE r AS ON UPDATE TO t DO (SELECT 1; SELECT 2); SELECT 3", 2)]
    [InlineData("CREATE OR REPLACE PROCEDURE p() BEGIN ATOMIC SELECT CASE WHEN a THEN 1 END; SELECT 2; END; SELECT 3", 2)]
    [InlineData("CREATE FUNCTION f() RETURNS int BEGIN ATOMIC SELECT 1 AS end; SELECT t.end, t.case FROM t; END; SELECT 3", 2)]
    [InlineData("CREATE FUNCTION f() RETURNS int BEGIN ATOMIC SELECT 1 AS case; SELECT (CASE a WHEN 1 THEN 2 END); END; SELECT 3", 2)]
    [InlineData("CREATE PROCEDURE f() BEGIN ATOMIC END; SELECT 3", 2)]
    [InlineData("CREATE /* x */ FUNCTION f() RETURNS int BEGIN /* y */ ATOMIC SELECT 1; END; SELECT 3", 2)]
    [InlineData("BEGIN; SELECT 1; END; CREATE TABLE begin (a int); SELECT 1", 5)]
    [InlineData("CREATE FUNCTION begin() RETURNS int LANGUAGE sql AS 'SELECT 1;'; SELECT 2", 2)]
    public void Semicolons_that_do_not_end_a_statement(string sql, int count)
    {
        Sql.Split(SourceText.From(sql)).Should().HaveCount(count);
        Parse(sql).Statements.Should().HaveCount(count);
    }

    [Theory]
    [InlineData("\\set x 1\nCREATE TABLE a (b int);\n\\echo done; \\echo it\r\nCREATE TABLE c (d int)", 2, "\\set x 1|CREATE TABLE a (b int)|\\echo done; \\echo it|CREATE TABLE c (d int)")]
    [InlineData("SELECT 1; \\q", 1, "SELECT 1|\\q")]
    [InlineData("SELECT (1 \\gexec now\nSELECT 2", 1, "SELECT (1|\\gexec now|SELECT 2")]
    [InlineData("\\connect a\n\n", 0, "\\connect a")]
    public void A_command_of_psql_ends_with_its_line(string sql, int statements, string parts)
    {
        var text = SourceText.From(sql);

        string.Join('|', Sql.Split(text).Select(text.GetText)).Should().Be(parts);
        Parse(sql).Statements.Should().HaveCount(statements);
        Parse(sql).Errors.Should().HaveCount(parts.Split('|').Length - statements);
    }

    [Fact]
    public void Deparse_accepts_parts_of_a_statement_and_refuses_what_is_not_sql()
    {
        var view = (ViewStmt)Parse("create view v as select  A.b+1  from T as a").Statements[0].Statement;
        var select = view.Query.SelectStmt;

        Sql.Deparse(select.TargetList[0].ResTarget.Val).Should().Be("a.b + 1");
        var refuse = () => Sql.Deparse(new Alias { Aliasname = "a" });
        refuse.Should().Throw<ArgumentException>();
    }

    [Theory]
    [InlineData("DROP TABLESPACE \"My X\"")]
    [InlineData("ALTER TABLE ALL IN TABLESPACE \"My X\" SET TABLESPACE \"My Y\"")]
    [InlineData("IMPORT FOREIGN SCHEMA \"My X\" FROM SERVER s INTO \"My Y\"")]
    [InlineData("CREATE TABLE t (a text COMPRESSION \"X\")")]
    public void Deparse_keeps_the_quotes_that_names_need(string sql) =>
        Sql.Deparse(Parse(sql).Statements[0].Statement).Should().Be(sql);

    [Fact]
    public void Deparse_quotes_names_in_deep_trees()
    {
        var deep = string.Concat(Enumerable.Repeat("coalesce(", 200)) + "1" + new string(')', 200);

        Sql.Deparse(Parse($"CREATE FUNCTION f(\"A\" int DEFAULT {deep}) RETURNS int LANGUAGE sql AS 'SELECT 1'").Statements[0].Statement)
            .Should().Contain("\"A\"");
    }

    /// <summary>A thread of .NET has little stack on Windows, and code that is not optimised yet needs a lot.</summary>
    [Theory]
    [InlineData("coalesce(", 200)]
    [InlineData("coalesce(", 600)]
    [InlineData("coalesce(", 1_900)]
    [InlineData("- ", 200)]
    [InlineData("- ", 1_900)]
    [InlineData("a || ", 200)]
    [InlineData("a || ", 1_900)]
    public void Deep_trees_do_not_need_a_large_stack(string start, int levels)
    {
        var deep = string.Concat(Enumerable.Repeat(start, levels)) + "1" + new string(')', start.EndsWith('(') ? levels : 0);
        var sql = $"CREATE FUNCTION f(\"A\" int DEFAULT {deep}) RETURNS int LANGUAGE sql AS 'SELECT 1'";
        string? result = null;
        IReadOnlyList<SqlSyntaxError> errors = [];

        var thread = new Thread(
            () =>
            {
                var script = Parse(sql);
                errors = script.Errors;
                result = script.Statements is [var only] ? Sql.Deparse(only.Statement) : null;
            },
            maxStackSize: 512 * 1024);
        thread.Start();
        thread.Join();

        // The parser refuses what is too deep for it, which happens earlier on Windows.
        if (levels == 200 || errors.Count == 0)
        {
            result.Should().Contain("\"A\"");
        }
        else
        {
            errors.Select(error => error.Kind).Should().Equal(SqlSyntaxErrorKind.TooComplex);
        }
    }

    [Fact]
    public void A_large_stack_gives_exceptions_back()
    {
        var run = () => DeepRecursion.Run<int>(() => throw new InvalidOperationException("x"));

        run.Should().Throw<InvalidOperationException>().WithMessage("x");
    }

    [Fact]
    public void Deparse_says_when_a_tree_is_too_deep()
    {
        var root = new Node { AConst = new() { Boolval = new() { Boolval = true } } };
        for (var depth = 0; depth < 20_000; depth++)
        {
            root = new() { BoolExpr = new() { Boolop = BoolExprType.NotExpr, Args = { root } } };
        }

        var deparse = () => Sql.Deparse(new SelectStmt { TargetList = { new Node { ResTarget = new() { Val = root } } }, LimitOption = LimitOption.Default, Op = SetOperation.SetopNone });

        deparse.Should().Throw<TooComplexStatementException>();
    }

    [Fact]
    public void Deparse_refuses_a_body_it_would_write_wrong()
    {
        var deparse = () => Sql.Deparse(Parse("CREATE FUNCTION f() RETURNS text LANGUAGE x AS 'a$'").Statements[0].Statement);

        deparse.Should().Throw<ArgumentException>();
    }

    [Fact]
    public void Parallel_results_equal_sequential_ones()
    {
        var scripts = Enumerable.Range(0, 1_000)
            .Select(index => string.Create(CultureInfo.InvariantCulture,
                $"CREATE TABLE \"é{index}\".t{index} (id int DEFAULT {index}); CREATE TABL x; SELECT '{index}'"))
            .ToArray();
        var expected = Array.ConvertAll(scripts, Describe);
        var mismatches = 0;

        var threads = Enumerable.Range(0, 8).Select(_ => new Thread(() =>
        {
            for (var index = 0; index < scripts.Length; index++)
            {
                if (Describe(scripts[index]) != expected[index])
                {
                    Interlocked.Increment(ref mismatches);
                }
            }
        })).ToArray();
        Array.ForEach(threads, thread => thread.Start());
        Array.ForEach(threads, thread => thread.Join());

        mismatches.Should().Be(0);

        static string Describe(string sql)
        {
            var script = Parse(sql);
            return string.Join('|', script.Statements.Select(statement => $"{statement.Span}{statement.Node}"))
                + string.Join('|', script.Errors);
        }
    }

    private static ParsedScript Parse(string sql) => Sql.ParseScript(SourceText.From(sql));
}
