CREATE TYPE e AS ENUM ('a', 'b', 'c');
COMMENT ON TYPE e IS 'before';
CREATE TYPE alone AS ENUM ('a', 'b');
CREATE TABLE t (id int PRIMARY KEY, a e DEFAULT 'b', l e[] NOT NULL DEFAULT '{a,b}', k e UNIQUE, other int, label text GENERATED ALWAYS AS (CASE a WHEN 'a' THEN 'x' ELSE 'y' END) STORED,
    CONSTRAINT a_ok CHECK (a <> 'c'), CONSTRAINT l_ok CHECK (l <> '{}'), EXCLUDE (a WITH =));
CREATE INDEX i ON t (a, other) WHERE a <> 'a';
CREATE INDEX g ON t USING gin (l);
CREATE INDEX x ON t ((coalesce(a, 'a')));
CREATE TABLE f (k e REFERENCES t (k), n int);
COMMENT ON COLUMN t.a IS 'A letter';
COMMENT ON INDEX i IS 'Fast';
