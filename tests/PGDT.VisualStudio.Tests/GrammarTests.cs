using PGDT.VisualStudio.Editor;

namespace PGDT.VisualStudio.Tests;

/// <summary>The colors of scripts. The tests of VS Code (grammar.test.ts) have the same cases, with its own engine.</summary>
[UnitTest]
public class GrammarTests
{
    [Fact]
    public void A_statement_has_colors() => Tokens("CREATE TABLE app.\"Order\" (name text DEFAULT 'it''s', data jsonb); -- note").Should().Equal(
        "CREATE keyword.other", "TABLE keyword.other", "\"Order\" variable.other.quoted", "text storage.type", "DEFAULT keyword.other",
        "'it string.quoted.single", "'' constant.character.escape", "s' string.quoted.single", "jsonb storage.type", "-- note comment.line.double-dash");

    [Fact]
    public void A_body_ends_with_its_own_tag()
    {
        var all = Tokens("CREATE FUNCTION f() RETURNS int LANGUAGE plpgsql AS $f$\nBEGIN\n  x := $a$ $$ text $a$;\n  RAISE NOTICE 'a';\nEND\n$f$;\nSELECT 1");

        all.Should().Contain(["BEGIN keyword.control.plpgsql", "RAISE keyword.control.plpgsql", ":= keyword.operator.assignment"]);
        all.TakeLast(3).Should().Equal("$f$ punctuation.definition.string.end", "SELECT keyword.other", "1 constant.numeric");
    }

    [Fact]
    public void Comments_can_be_in_comments() => Tokens("/* a /* b\n */ c */ SELECT").Last().Should().Be("SELECT keyword.other");

    [Fact]
    public void States_are_equal_when_what_follows_has_the_same_colors()
    {
        State("/* a").Should().Be(State("SELECT 1; /* b"));
        State("/* a").Should().NotBe(State("/* /* a"));
        State("DO $a$").Should().NotBe(State("DO $b$"));
        State("SELECT 1 -- note").Should().Be(Grammar.Sql.Start);

        static Grammar.State State(string text) => Grammar.Tokenize(text, Grammar.Sql.Start, null);
    }

    [Fact]
    public void After_a_change_each_line_has_the_state_of_a_new_text()
    {
        string[] pieces = ["SELECT 1", "/*", "*/", "'", "$a$", "$b$", "AS $$", "$$", "--", "\n", "\n\n", "", "x"];
        var random = new Random(20261230);
        for (var attempt = 0; attempt < 300; attempt++)
        {
            var text = Some(12);
            var states = new LineStates(Grammar.Sql);
            for (var step = 0; step < 8; step++)
            {
                states.Before(random.Next(Lines(text).Length), number => Lines(text)[number]);
                var (start, length, added) = (random.Next(text.Length + 1), random.Next(12), Some(3));
                length = Math.Min(length, text.Length - start);
                var changed = text[..start] + added + text[(start + length)..];
                var before = text;
                var (first, last) = (LineOf(changed, start), LineOf(changed, start + added.Length));

                var end = states.Change(first, last, Lines(changed).Length - Lines(text).Length, Lines(changed).Length, number => Lines(changed)[number]);

                text = changed;
                var fresh = new LineStates(Grammar.Sql);
                for (var number = 0; number < Lines(text).Length; number++)
                {
                    states.Before(number, other => Lines(text)[other]).Should().Be(fresh.Before(number, other => Lines(text)[other]), "line {0} of {1} after {2}", number, text, before);
                }

                end.Should().BeInRange(last, Lines(text).Length - 1);
            }
        }

        string Some(int most) => string.Concat(Enumerable.Range(0, random.Next(most)).Select(_ => pieces[random.Next(pieces.Length)] + (random.Next(3) == 0 ? "\n" : " ")));
        static string[] Lines(string text) => text.Split('\n');
        static int LineOf(string text, int position) => text.AsSpan(0, position).Count('\n');
    }

    private static List<string> Tokens(string text)
    {
        var state = Grammar.Sql.Start;
        var parts = new List<(string Text, string Scope)>();
        var end = 0;
        foreach (var line in text.Split('\n'))
        {
            state = Grammar.Tokenize(line, state, (start, length, scope) =>
            {
                var part = line.Substring(start, length);
                scope = scope.Replace(".pgdt", "", StringComparison.Ordinal);
                if (parts.Count > 0 && parts[^1].Scope == scope && start == end)
                {
                    parts[^1] = (parts[^1].Text + part, scope);
                }
                else
                {
                    parts.Add((part, scope));
                }

                end = start + length;
            });
            parts.Add(("", ""));
        }

        return [.. parts.Where(part => part.Text.Trim().Length > 0 && !part.Scope.StartsWith("meta.", StringComparison.Ordinal)).Select(part => $"{part.Text.Trim()} {part.Scope}")];
    }
}
