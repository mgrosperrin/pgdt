CREATE SCHEMA app;
CREATE COLLATION app.plain (LOCALE = 'C');
CREATE COLLATION app.two (LC_COLLATE = 'C', LC_CTYPE = 'POSIX');
CREATE COLLATION app.same (LC_COLLATE = 'C', LC_CTYPE = 'C');
CREATE COLLATION app.utf (PROVIDER = libc, LOCALE = 'C.utf8');
CREATE COLLATION app.german (PROVIDER = icu, LOCALE = 'de_DE');
CREATE COLLATION app.tag (PROVIDER = icu, LOCALE = 'de-DE');
CREATE COLLATION app."Phone Book" (PROVIDER = 'ICU', LOCALE = 'de-u-co-phonebk');
CREATE COLLATION app.numbers (PROVIDER = icu, LOCALE = 'en-u-kn-true-ks-level2', DETERMINISTIC = off);
CREATE COLLATION app.case_insensitive (DETERMINISTIC = false, LOCALE = 'und-u-ks-level2', PROVIDER = icu);
CREATE COLLATION IF NOT EXISTS app.root (PROVIDER = icu, LOCALE = 'und', DETERMINISTIC);
COMMENT ON COLLATION app.case_insensitive IS 'É = é';
ALTER COLLATION app.german OWNER TO app_owner;

CREATE COLLATION unqualified (LOCALE = 'C');
CREATE DOMAIN app.label AS text COLLATE app.german;
CREATE TYPE app.pair AS (a text COLLATE app.german, b integer);
CREATE TYPE app.words AS RANGE (SUBTYPE = text, COLLATION = app.german);
CREATE TABLE t (
    id integer PRIMARY KEY,
    a text COLLATE app.german NOT NULL,
    b text COLLATE app.case_insensitive UNIQUE,
    c text COLLATE unqualified,
    d text COLLATE "default",
    e app.label,
    f app.pair,
    g app.words,
    h text GENERATED ALWAYS AS (a || 'x') STORED,
    CHECK (a > 'b' COLLATE app.plain)
);
CREATE INDEX i ON t (a, c COLLATE app.german, (a || c) COLLATE app.plain);
CREATE VIEW v AS SELECT a, b COLLATE app.plain AS b, max(c) AS c FROM t GROUP BY a, b ORDER BY a COLLATE app.tag;
CREATE FUNCTION f(x text) RETURNS boolean LANGUAGE sql IMMUTABLE RETURN x COLLATE app.german > 'b';
CREATE POLICY p ON t USING (b = 'x' COLLATE app.case_insensitive);
ALTER TABLE t ENABLE ROW LEVEL SECURITY;
CREATE TABLE parted (a text COLLATE app.german) PARTITION BY RANGE (a COLLATE app.plain);
CREATE COLLATION with_encoding (PROVIDER = icu, LOCALE = 'de_DE.UTF-8');
CREATE COLLATION with_posix (PROVIDER = icu, LOCALE = 'en_US_POSIX');
CREATE COLLATION old_hebrew (PROVIDER = icu, LOCALE = 'iw'); CREATE COLLATION old_indonesian (PROVIDER = icu, LOCALE = 'in_ID');
