using PGDT.Text;

namespace PGDT.Parsing.Tests;

[UnitTest]
public class PlpgsqlTests
{
    [Fact]
    public void A_body_gives_its_embedded_queries()
    {
        var result = Parse("CREATE FUNCTION f(a int) RETURNS int LANGUAGE plpgsql AS $$ BEGIN PERFORM * FROM app.t WHERE id = a; RETURN 1; END $$");

        result.Function!.Queries().Should().Equal("SELECT * FROM app.t WHERE id = a", "1");
        result.Error.Should().BeNull();
        result.UnsupportedReason.Should().BeNull();
    }

    // libpg_query refuses every one of these without the temporary type names.
    [Theory]
    [InlineData("a app.t", "int", "")]
    [InlineData("a app.t[] DEFAULT ARRAY[]::app.t[]", "int", "")]
    [InlineData("VARIADIC a text[]", "int", "")]
    [InlineData("VARIADIC a app.t[]", "int", "")]
    [InlineData("a app.orders.id%TYPE", "int", "")]
    [InlineData("INOUT a app.t, OUT b \"My Schema\".\"T\"", "record", "")]
    [InlineData("", "app.t", "")]
    [InlineData("", "SETOF app.t", "")]
    [InlineData("", "TABLE (a int, b app.t)", "")]
    [InlineData("", "int", "v app.t;")]
    [InlineData("", "int", "v CONSTANT app . t [] NOT NULL := ARRAY[]::app.t[];")]
    [InlineData("", "int", "v \"My Schema\".\"T;\"; w app.t(10, 2) DEFAULT 1;")]
    [InlineData("", "int", "v app.t%ROWTYPE[]; w app.t.c%TYPE[];")]
    [InlineData("", "int", "v app.t%ROWTYPE; w app.t.c%TYPE;")]
    [InlineData("", "int", "c CURSOR (a app.t, b numeric(10, 2), d app.u) FOR SELECT a; e NO SCROLL CURSOR FOR SELECT 1; v app.t;")]
    [InlineData("a int", "int", "b ALIAS FOR a; v app.t;")]
    [InlineData("\"Arg 1\" int, \"order\" text", "int", "v \"Arg 1\".\"T\"; w int := \"Arg 1\"; x ALIAS FOR \"order\";")]
    public void Qualified_type_names_are_supported(string parameters, string returnType, string declarations)
    {
        var result = Parse($"CREATE FUNCTION app.f({parameters}) RETURNS {returnType} LANGUAGE plpgsql AS $x$ DECLARE {declarations} BEGIN PERFORM 1; END $x$");

        (result.Error?.Detail ?? result.UnsupportedReason).Should().BeNull();
        result.Function!.Queries().Should().Contain("SELECT 1");
    }

    // The parser takes a type it does not know for a composite one, and PostgreSQL would accept all of these.
    [Theory]
    [InlineData("", "a app.status; b int;", "SELECT 1, 2 INTO a, b;")]
    [InlineData("", "a citext; b status; r record;", "SELECT 1, 2 INTO a, b; r.x := 1;")]
    [InlineData("", "a app.status; r app.orders;", "SELECT 1, 2 INTO a, r.id;")]
    [InlineData("OUT a app.status, OUT b status", "", "SELECT 1, 2 INTO a, b;")]
    [InlineData("", "a citext[]; b status ARRAY[4]; c app.status[3][];", "a[1] := 'x'; SELECT 1, 2 INTO a, b;")]
    [InlineData("", "a app.point;", "a.x := 1;")]
    [InlineData("a citext[]", "", "PERFORM 1;")]
    public void Unknown_types_are_scalars_or_records_as_needed(string parameters, string declarations, string body)
    {
        var result = Parse($"CREATE PROCEDURE f({parameters}) LANGUAGE plpgsql AS $x$ DECLARE {declarations} BEGIN {body} END $x$");

        (result.Error?.Detail ?? result.UnsupportedReason).Should().BeNull();
    }

    [Fact]
    public void A_doubt_about_a_type_is_not_an_error()
    {
        // "a.x" is a column here, but makes "a" look like a record.
        var result = Parse("CREATE PROCEDURE f() LANGUAGE plpgsql AS $$ DECLARE a app.status; b int; BEGIN SELECT a.x, 2 INTO a, b FROM a; END $$");

        result.Error.Should().BeNull();
        result.UnsupportedReason.Should().NotBeNull();
    }

    [Fact]
    public void Variables_have_their_type_as_written()
    {
        const string Sql = "CREATE FUNCTION f() RETURNS int LANGUAGE plpgsql AS ' DECLARE A app.t := ''é''; \"b C\" CONSTANT \"X\".y [] := 1;\n c app.t.id%TYPE; d CURSOR FOR SELECT 1; e numeric(10, 2)[]; BEGIN RETURN 1; END '";
        var result = Parse(Sql);

        result.Variables.Select(variable => $"{variable.Name}: {variable.TypeName}")
            .Should().Equal("a: app.t", "b C: \"X\".y []", "c: app.t.id%TYPE", "e: numeric(10, 2)[]");
        SourceText.From(Sql).GetText(result.Variables[3].TypeSpan).Should().Be("numeric(10, 2)[]");
    }

    [Fact]
    public void Nested_blocks_and_names_that_look_like_keywords_are_read()
    {
        var result = Parse("""
            CREATE FUNCTION f() RETURNS trigger LANGUAGE plpgsql AS $$
            <<outer>>
            DECLARE a app.t;
            BEGIN
                DECLARE b app.u; BEGIN NEW.x := a.b; END;
                IF TG_OP = 'INSERT' THEN RETURN NEW; END IF;
                RETURN OLD;
            EXCEPTION WHEN division_by_zero THEN RAISE;
            END
            $$
            """);

        result.Function!.Queries().Should().Equal("NEW.x := a.b", "TG_OP = 'INSERT'");
    }

    [Theory]
    [InlineData("$$\nDECLARE\n  v app.t;\nBEGIN\n  v := 1 +;\nEND $$", 4, 2, "v := 1 +;")]
    [InlineData("$$ BEGIN\n  RETURN 'x'\nEND $$", 1, 2, "RETURN 'x'")]
    [InlineData("$$ BEGIN\n  IF a THEN\n    NULL;\nEND; $$", 3, 3, ";")]
    [InlineData("$$ DECLARE v int; BEGIN\n  v := 2 *\n 1 + * 3;\nEND $$", 2, 5, "*")]
    [InlineData("'BEGIN\n  PERFORM ''é''; zz := 1;\nEND'", 1, 17, "zz")]
    [InlineData("$$\nDECLARE a int;\n A text;\nBEGIN\nEND $$", 2, 1, "A")]
    [InlineData("$$ BEGIN\n RETURN NEXT 1;\nEND $$", 1, 8, "NEXT")]
    [InlineData("$$ BEGIN\n INSERT INTO t VALUEZ (1); \nEND $$", 1, 15, "VALUEZ")]
    [InlineData("$$ BEGIN\n PERFORM 'x; \nEND $$", 1, 9, "'x; \nEND ")]
    public void Errors_point_at_the_token_or_the_statement(string body, int bodyLine, int character, string text)
    {
        var script = $"-- é\nCREATE FUNCTION f(a int)\nRETURNS int LANGUAGE plpgsql AS {body}";
        var statement = PostgresSqlParser.Instance.ParseScript(SourceText.From(script)).Statements[0];

        var error = PostgresSqlParser.Instance.ParsePlpgsql(statement).Error!;

        // The body starts on the third line.
        statement.Script.Source.GetText(error.Span).Should().Be(text);
        statement.Script.Source.GetLinePosition(error.Span.Start).Should().Be(new LinePosition(2 + bodyLine, character));
    }

    [Fact]
    public void Messages_have_the_original_type_names()
    {
        var error = Parse("CREATE FUNCTION f() RETURNS int LANGUAGE plpgsql AS $$ DECLARE v app.t oops; BEGIN RETURN 1; END $$").Error!;

        error.Detail.Should().Contain("oops").And.NotContain("pgdt_type");
    }

    [Fact]
    public void A_routine_in_another_language_is_refused()
    {
        var parse = () => Parse("CREATE FUNCTION f() RETURNS int LANGUAGE sql AS 'SELECT 1'");

        parse.Should().Throw<ArgumentException>();
    }

    [Fact]
    public void A_body_that_contains_dollar_quotes_is_read()
    {
        var result = Parse("CREATE FUNCTION f() RETURNS text LANGUAGE plpgsql AS $a$ BEGIN RETURN $$x$$; END $a$");

        result.Function!.Queries().Should().Equal("$$x$$");
    }

    private static PlpgsqlParseResult Parse(string sql)
    {
        var script = PostgresSqlParser.Instance.ParseScript(SourceText.From(sql));
        script.Errors.Should().BeEmpty();
        return PostgresSqlParser.Instance.ParsePlpgsql(script.Statements[0]);
    }
}
