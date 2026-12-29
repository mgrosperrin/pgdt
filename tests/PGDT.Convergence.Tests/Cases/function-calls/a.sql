CREATE TYPE m AS ENUM ('a', 'b');
CREATE TYPE c AS (x int, y text);
CREATE DOMAIN d AS text;
CREATE FUNCTION f1(a m, b m[], c c, d d) RETURNS int LANGUAGE sql IMMUTABLE AS 'SELECT 1';
CREATE FUNCTION f2(a text, b numeric DEFAULT 1, c varchar DEFAULT 'x') RETURNS text LANGUAGE sql IMMUTABLE AS 'SELECT a';
CREATE FUNCTION f3(VARIADIC a text[]) RETURNS text LANGUAGE sql IMMUTABLE AS 'SELECT a[1]';
CREATE FUNCTION f4(a anyelement, b anyarray) RETURNS anyelement LANGUAGE sql IMMUTABLE AS 'SELECT a';
CREATE FUNCTION f5(a int) RETURNS int LANGUAGE sql IMMUTABLE AS 'SELECT a';
CREATE FUNCTION f5(a bigint) RETURNS bigint LANGUAGE sql IMMUTABLE AS 'SELECT a';
CREATE FUNCTION f5(a text) RETURNS text LANGUAGE sql IMMUTABLE AS 'SELECT a';
CREATE FUNCTION f6(OUT a int, b date) LANGUAGE sql IMMUTABLE AS 'SELECT 1';
CREATE TABLE t (
    a int DEFAULT f1('a', '{a,b}', ROW (1, 'x'), 'x'),
    b text DEFAULT f2('x'),
    c text DEFAULT f2('x', 2, 'y') || 'z',
    d text DEFAULT f2(c => 'y', a => 'x'),
    e text DEFAULT f3('x', 'y'),
    f text DEFAULT f3(VARIADIC ARRAY['x', 'y']),
    g int DEFAULT f4(1, ARRAY[1, 2]),
    h bigint DEFAULT f5(1),
    i text DEFAULT f5('x'),
    j bigint DEFAULT f5(2::bigint),
    k int DEFAULT f6('2020-01-01'),
    v varchar(5),
    CHECK (f1('a', ARRAY['a', 'b']::m[], ROW (1, 'x'), 'x') > 0),
    CHECK (f2(v) = 'x' AND f2(v, 1) <> 'y'),
    CHECK (f3(v, 'x') = 'x'),
    CHECK (f4(a, ARRAY[1]) IN (1, 2)),
    CHECK (f5(h) > 1 AND f5(a) > 1 AND f5(v) > 'a'),
    CHECK (f5(length(v)) = f5(a + 1)),
    CHECK (f6('2020-01-01') = a)
);
CREATE VIEW w1 AS SELECT f2(v) AS a, f5(a) AS b FROM t;
CREATE VIEW w2 AS SELECT f1('a', '{b}', NULL, 'x') AS c;
CREATE VIEW w3 AS SELECT f6(now()::date) AS d;
CREATE VIEW w4 AS SELECT f4('x'::text, '{a}') AS e;
CREATE VIEW w5 AS SELECT a FROM t WHERE f2(v, 2) = 'x' AND f5(1) = 1;
