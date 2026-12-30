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

    [Theory]
    [InlineData("k int", "int", "RETURN g.k;")]
    [InlineData("k int", "int", "RETURN g.k + 1;")]
    [InlineData("k int", "int", "RETURN k;")]
    [InlineData("k int", "int", "RETURN (g.k);")]
    [InlineData("k int", "app.t", "RETURN g.k;")]
    [InlineData("OUT k int", "int", "g.k := 1; RETURN;")]
    public void A_parameter_can_have_the_name_of_the_function(string parameters, string returns, string body) =>
        Parse($"CREATE FUNCTION app.g({parameters}) RETURNS {returns} LANGUAGE plpgsql AS $$ BEGIN {body} END $$").Error.Should().BeNull();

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
    [InlineData("", "a app.d COLLATE \"C\";", "")]
    [InlineData("", "a app.collate COLLATE \"C\"; b app.collate;", "")]
    [InlineData("", "a app.d;", "GET DIAGNOSTICS a = ROW_COUNT;")]
    [InlineData("INOUT a app.d", "", "GET DIAGNOSTICS a = ROW_COUNT;")]
    [InlineData("", "a app.d; b int;", "FOR a, b IN SELECT 'x', 1 LOOP END LOOP;")]
    public void Unknown_types_are_scalars_or_records_as_needed(string parameters, string declarations, string body)
    {
        var result = Parse($"CREATE PROCEDURE f({parameters}) LANGUAGE plpgsql AS $x$ DECLARE {declarations} BEGIN {body} END $x$");

        (result.Error?.Detail ?? result.UnsupportedReason).Should().BeNull();
    }

    // "a.x" is a column here, but makes "a" look like a record.
    [Theory]
    [InlineData("SELECT a.x, 2 INTO a, b FROM a;")]
    [InlineData("FOR a, b IN SELECT 'x', 1 LOOP END LOOP; PERFORM a.x FROM a;")]
    public void A_doubt_about_a_type_is_not_an_error(string body)
    {
        var result = Parse($"CREATE PROCEDURE f() LANGUAGE plpgsql AS $$ DECLARE a app.status; b int; BEGIN {body} END $$");

        result.Error.Should().BeNull();
        result.UnsupportedReason.Should().NotBeNull();
    }

    [Fact]
    public void A_body_too_deep_for_the_library_is_not_an_error()
    {
        var body = string.Concat(Enumerable.Repeat("IF true THEN ", 30)) + "NULL;" + string.Concat(Enumerable.Repeat(" END IF;", 30));
        var result = Parse($"CREATE PROCEDURE f() LANGUAGE plpgsql AS $$ BEGIN {body} END $$");

        result.Error.Should().BeNull();
        result.UnsupportedReason.Should().NotBeNull();
    }

    [Theory]
    [InlineData("double precision[]")]
    [InlineData("timestamp(3) with time zone [] ")]
    [InlineData("character varying(3)")]
    [InlineData("interval day to second(3)")]
    [InlineData("numeric(10, 2) ARRAY[4]")]
    public void Types_of_several_words_are_whole(string type)
    {
        foreach (var rest in (string[])["", ":= NULL", "= NULL", "DEFAULT NULL", "NOT NULL := 1"])
        {
            Parse($"CREATE PROCEDURE f() LANGUAGE plpgsql AS $$ DECLARE a {type} {rest}; b int; BEGIN END $$")
                .Variables.Select(variable => variable.TypeName).Should().Equal(type.Trim(), "int");
        }
    }

    [Fact]
    public void Declare_can_be_the_name_of_a_column()
    {
        var result = Parse("CREATE PROCEDURE f() LANGUAGE plpgsql AS $$ #variable_conflict use_column\nDECLARE x int; BEGIN SELECT t.declare FROM app.t AS t INTO x; PERFORM declare FROM app.t; PERFORM CASE WHEN true THEN declare END FROM app.t; END $$");

        result.Function!.Queries().Should().Equal("SELECT t.declare FROM app.t AS t", "SELECT declare FROM app.t",
            "SELECT CASE WHEN true THEN declare END FROM app.t");
        result.Variables.Should().ContainSingle();
    }

    [Fact]
    public void Only_ascii_letters_are_folded()
    {
        var result = Parse("CREATE PROCEDURE f() LANGUAGE plpgsql AS $$ DECLARE a text COLLATE \"C\"; ÉTAT app.d; BEGIN ÉTAT := 1; END $$");

        result.Error.Should().BeNull();
        result.Variables[1].Name.Should().Be("État");
    }

    [Theory]
    [InlineData("'BEGIN '\n' zz := 1; END'")]
    [InlineData("E'BEGIN\\n zz := 1; END'")]
    public void An_error_in_a_body_with_other_lines_than_the_script_points_at_the_whole_body(string body)
    {
        var statement = PostgresSqlParser.Instance.ParseScript(SourceText.From($"CREATE PROCEDURE f() LANGUAGE plpgsql AS {body}")).Statements[0];

        var error = PostgresSqlParser.Instance.ParsePlpgsql(statement).Error!;

        statement.Script.Source.GetText(error.Span).Should().Be(body[(body.IndexOf('\'', StringComparison.Ordinal) + 1)..^1]);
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
    [InlineData("$$\nDECLARE a app.t[]; b int[4] NOT NULL := '{}'; c app.t ARRAY[2]; d int[][];\nBEGIN\n  a := 1 +;\nEND $$", 3, 2, "a := 1 +;")]
    [InlineData("$$\nDECLARE a app.t[3]; b oops oops app.t[];\nBEGIN\nEND $$", 1, 27, "oops")]
    public void Errors_point_at_the_token_or_the_statement(string body, int bodyLine, int character, string text)
    {
        var script = $"-- é\nCREATE FUNCTION f(a int)\nRETURNS int LANGUAGE plpgsql AS {body}";
        var statement = PostgresSqlParser.Instance.ParseScript(SourceText.From(script)).Statements[0];

        var error = PostgresSqlParser.Instance.ParsePlpgsql(statement).Error!;

        // The body starts on the third line.
        statement.Script.Source.GetText(error.Span).Should().Be(text);
        statement.Script.Source.GetLinePosition(error.Span.Start).Should().Be(new LinePosition(2 + bodyLine, character));
    }

    // The next declaration is not a part of the type, nor read twice.
    [Theory]
    [InlineData("x app.d[; y app.d];")]
    [InlineData("x app.d[y];")]
    [InlineData("x app.d(; y app.d);")]
    [InlineData("c CURSOR (x app.d[1, y app.d]) FOR SELECT 1;")]
    [InlineData("c CURSOR (x app.d(1, y app.d; z app.d)) FOR SELECT 1;")]
    [InlineData("x app.d[1")]
    [InlineData("x int); y app.d; c CURSOR (z int) FOR SELECT 1; w int COLLATE \"C\";")]
    [InlineData("x numeric(1; y app.d) COLLATE \"C\"; z app.d;")]
    [InlineData("c CURSOR (x int; y app.d; z numeric(1, a app.d);")]
    [InlineData("x app.d%; y int;")]
    [InlineData("x app.d%y;")]
    public void A_type_that_is_not_closed_is_an_error(string declarations)
    {
        var result = Parse($"CREATE FUNCTION f() RETURNS void LANGUAGE plpgsql AS $x$ DECLARE {declarations} BEGIN END $x$");

        result.Error.Should().NotBeNull();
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

    [Fact]
    public void A_body_that_ends_with_a_dollar_quote_is_read()
    {
        Parse("CREATE PROCEDURE f() LANGUAGE plpgsql AS $a$ BEGIN END; -- $$$a$").Function.Should().NotBeNull();

        Parse("CREATE PROCEDURE f() LANGUAGE plpgsql AS $a$ BEGIN nope $$x$$; END $a$").Error.Should().NotBeNull();
    }

    private static PlpgsqlParseResult Parse(string sql)
    {
        var script = PostgresSqlParser.Instance.ParseScript(SourceText.From(sql));
        script.Errors.Should().BeEmpty();
        return PostgresSqlParser.Instance.ParsePlpgsql(script.Statements[0]);
    }
}
