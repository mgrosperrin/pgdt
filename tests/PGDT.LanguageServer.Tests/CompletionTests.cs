namespace PGDT.LanguageServer.Tests;

[UnitTest]
public class CompletionTests
{
    [Theory]

    // What starts.
    [InlineData("cre|", "create_table create_view create_materialized_view create_function create_procedure create_trigger create_index create_unique_index")]
    [InlineData("CREATE TAB|", "TABLE UNLOGGED_TABLE")]
    [InlineData("COMMENT ON COL|", "COLUMN COLLATION")]
    [InlineData("CREATE TABLE |", "")]

    // Tables.
    [InlineData("SELECT * FROM |", "app.orders app.paid app.users app.name_of app.touch app")]
    [InlineData("SELECT * FROM us|", "app.users")]
    [InlineData("SELECT * FROM app.|", "orders paid users name_of touch")]
    [InlineData("SELECT * FROM app.orders o JOIN app.u|", "users")]
    [InlineData("SELECT * FROM app.orders, us|", "app.users")]
    [InlineData("WITH recent AS (SELECT id FROM app.orders) SELECT * FROM rec|", "recent")]
    [InlineData("INSERT INTO pa|", "app.paid")]
    [InlineData("ALTER TABLE ord|", "app.orders")]
    [InlineData("CREATE TABLE app.x (id int REFERENCES us|", "app.users")]
    [InlineData("CREATE INDEX i ON ord|", "app.orders")]

    // Columns.
    [InlineData("SELECT | FROM app.users", "email id users")]
    [InlineData("SELECT u.| FROM app.users u", "email id")]
    [InlineData("SELECT u.e| FROM app.users AS u", "email")]
    [InlineData("SELECT * FROM app.users u JOIN app.orders o ON o.| = u.id", "id \"Total\" user_id")]
    [InlineData("SELECT o.id FROM app.orders o WHERE o.user_id = (SELECT us| FROM app.users)", "users user_id")]
    [InlineData("SELECT o.id FROM app.orders o WHERE us|", "user_id")]
    [InlineData("SELECT id FROM app.orders UNION SELECT em| FROM app.users", "email")]
    [InlineData("SELECT s.| FROM (SELECT id, email AS mail, count(*) AS number FROM app.users) s", "id mail number")]
    [InlineData("WITH w AS (SELECT u.*, 1 AS one FROM app.users u) SELECT w.| FROM w", "email id one")]
    [InlineData("WITH w (a, b) AS (SELECT 1, 2) SELECT w.| FROM w", "a b")]
    [InlineData("INSERT INTO app.users (|", "email id")]
    [InlineData("UPDATE app.users SET em|", "email")]
    [InlineData("CREATE TABLE app.x (id int REFERENCES app.users (|", "email id")]
    [InlineData("CREATE TABLE app.x (first int, second text, CHECK (fi|", "first")]
    [InlineData("CREATE TABLE app.x (first int, second text, PRIMARY KEY (|))", "first second")]
    [InlineData("CREATE INDEX i ON app.orders (us|", "user_id")]
    [InlineData("COMMENT ON COLUMN app.users.|", "email id")]
    [InlineData("GRANT SELECT (|) ON app.users TO app_reader", "email id")]

    // Types.
    [InlineData("CREATE TABLE app.x (state st|", "app.state")]
    [InlineData("CREATE TABLE app.x (id bigi|", "bigint")]
    [InlineData("SELECT '1'::numer|", "numeric")]
    [InlineData("SELECT CAST(1 AS smalli|", "smallint")]
    [InlineData("CREATE DOMAIN app.d AS integ|", "integer")]
    [InlineData("CREATE FUNCTION app.f(first app.|", "orders paid state users")]
    [InlineData("CREATE FUNCTION app.f() RETURNS sta|", "app.state")]

    // Routines.
    [InlineData("SELECT name_|", "app.name_of")]
    [InlineData("SELECT app.name|(1)", "name_of")]
    [InlineData("SELECT date_tru|", "date_trunc")]
    [InlineData("CREATE TRIGGER t BEFORE INSERT ON app.users FOR EACH ROW EXECUTE FUNCTION tou|", "app.touch")]

    // Others.
    [InlineData("ALTER TABLE app.users OWNER TO |", "app_owner app_reader")]
    [InlineData("GRANT SELECT ON app.users TO app_owner, app_r|", "app_reader")]
    [InlineData("CREATE EXTENSION pg_tr|", "pg_trgm")]
    [InlineData("CREATE FUNCTION f() RETURNS int LANGUAGE sql SET search_p|", "search_path")]
    [InlineData("CREATE FUNCTION f() RETURNS int LANGUAGE plp|", "plpgsql")]
    [InlineData("GRANT USAGE ON SCHEMA a|", "app")]

    // Names with quotes.
    [InlineData("SELECT o.\"| FROM app.orders o", "\"id\" \"Total\" \"user_id\"")]
    [InlineData("SELECT o.\"To|\" FROM app.orders o", "\"Total\"")]

    // Bodies.
    [InlineData("CREATE FUNCTION app.f(wanted int) RETURNS int LANGUAGE plpgsql AS $$ DECLARE found int; BEGIN SELECT id INTO found FROM app.us|; END $$;", "users")]
    [InlineData("CREATE FUNCTION app.f(wanted int) RETURNS int LANGUAGE plpgsql AS $$ DECLARE found int; BEGIN RETURN wan|", "wanted")]
    [InlineData("CREATE FUNCTION app.f(wanted int) RETURNS int LANGUAGE plpgsql AS $$ DECLARE state sta|", "app.state")]
    [InlineData("CREATE FUNCTION app.f(wanted int) RETURNS int LANGUAGE plpgsql AS $$ BEGIN IF true THEN PERF|", "PERFORM")]
    [InlineData("CREATE FUNCTION app.touch() RETURNS trigger LANGUAGE plpgsql AS $$ BEGIN NEW.|", "email id")]
    [InlineData("CREATE FUNCTION app.f() RETURNS bigint LANGUAGE sql AS 'SELECT 1'; SELECT 'app.|'", "")]
    [InlineData("-- FROM app.|", "")]
    [InlineData("SELECT 1.|", "")]
    [InlineData("SELECT * FROM app.users, LATERAL (SELECT 1 AS one) s WHERE s.|", "one")]
    [InlineData("SELECT 1; /* from x |", "")]
    public async Task Proposals_follow_what_is_before(string text, string expected)
    {
        await using var workspace = Example();
        var client = await workspace.ConnectAsync();

        var found = await client.CompleteAsync(text);

        // The nearest comes first, and what is only close follows.
        (expected.Length == 0 ? found : found.Length > expected.Length ? found[..expected.Length] : found).Should().Be(expected);
    }

    private static TestWorkspace Example() => new TestWorkspace().Project("shop.pgproj").File("edit.sql", "").File("shop.sql", """
        CREATE SCHEMA app;
        CREATE TABLE app.users (id bigint CONSTRAINT users_pkey PRIMARY KEY, email text);
        CREATE TABLE app.orders (id bigint CONSTRAINT orders_pkey PRIMARY KEY, user_id bigint CONSTRAINT orders_user REFERENCES app.users, "Total" numeric);
        CREATE VIEW app.paid AS SELECT o.id FROM app.orders AS o;
        CREATE TYPE app.state AS ENUM ('new', 'sent');
        CREATE FUNCTION app.name_of(id bigint, separator text DEFAULT ',') RETURNS text LANGUAGE sql RETURN 'x';
        CREATE FUNCTION app.touch() RETURNS trigger LANGUAGE plpgsql AS $$ BEGIN RETURN NEW; END $$;
        CREATE TRIGGER touch BEFORE UPDATE ON app.users FOR EACH ROW EXECUTE FUNCTION app.touch();
        """).Roles("app_owner", "app_reader");

    [Theory]
    [InlineData("SELECT \"|\" FROM app.users;", "\"\"")]
    [InlineData("SELECT \"em| FROM app.users;", "\"em")]
    [InlineData("SELECT \"em|ail\" FROM app.users;", "\"email\"")]
    [InlineData("SELECT * FROM app.\"us|", "\"us")]
    [InlineData("SELECT * FROM app.\"|", "\"")]
    [InlineData("SELECT * FROM app.us|ers", "us")]
    public async Task A_proposal_replaces_the_quotes_too(string text, string replaced)
    {
        await using var workspace = new TestWorkspace().Project("p.pgproj").File("a.sql", "CREATE SCHEMA app; CREATE TABLE app.users (id int, email text);").File("edit.sql", "");
        var client = await workspace.ConnectAsync();
        var items = (await client.AskWhileWritingAsync("textDocument/completion", "edit.sql", text))!["items"]!.AsArray();
        items.Should().NotBeEmpty();
        var range = items[0]!["textEdit"]!["range"]!;
        text.Replace("|", "", StringComparison.Ordinal)[(int)range["start"]!["character"]!..(int)range["end"]!["character"]!].Should().Be(replaced);
    }
}
