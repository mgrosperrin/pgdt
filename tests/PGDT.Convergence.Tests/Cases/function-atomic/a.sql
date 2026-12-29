CREATE SCHEMA app;
CREATE TABLE app.t (a integer PRIMARY KEY, b text NOT NULL, c timestamptz DEFAULT now(), n int[]);
CREATE TYPE app.pair AS (x int, y text);
CREATE FUNCTION app.r1(a int, b int DEFAULT 2) RETURNS int IMMUTABLE RETURN a + b;
CREATE FUNCTION app.r2(k int) RETURNS boolean LANGUAGE sql STABLE RETURN EXISTS (SELECT 1 FROM app.t WHERE a = k);
CREATE FUNCTION app.r3(int, text) RETURNS text LANGUAGE sql RETURN $2 || $1::text || lower($2);
CREATE FUNCTION app.r4(p app.pair) RETURNS int LANGUAGE sql RETURN (p).x + p.x;
CREATE FUNCTION app.r5(v text) RETURNS text LANGUAGE sql RETURN CASE WHEN v IN ('a', 'b') THEN 'x' WHEN v LIKE 'c%' THEN v ELSE coalesce(v, '-') END;
CREATE FUNCTION app.a1(k int) RETURNS SETOF app.t LANGUAGE sql BEGIN ATOMIC SELECT * FROM app.t WHERE a = k ORDER BY b; END;
CREATE FUNCTION app.a2(k int) RETURNS bigint LANGUAGE sql BEGIN ATOMIC
    SELECT 1;
    SELECT count(*) FROM app.t x WHERE x.a > a2.k AND x.b <> 'z';
END;
CREATE FUNCTION app.a3() RETURNS void LANGUAGE sql BEGIN ATOMIC END;
CREATE FUNCTION app.a4() RETURNS TABLE (k int, total bigint) LANGUAGE sql BEGIN ATOMIC SELECT t.a, count(*) FROM app.t, unnest(n) AS e GROUP BY t.a; END;
