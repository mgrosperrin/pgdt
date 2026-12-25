CREATE COLLATION ci (PROVIDER = icu, LOCALE = 'und-u-ks-level1', DETERMINISTIC = false);
CREATE DOMAIN name_t AS text COLLATE ci DEFAULT 'x'; CREATE DOMAIN other_t AS name_t; CREATE TYPE pair AS (a name_t, b text COLLATE ci);
CREATE TABLE t (a int, d name_t, l name_t[], o other_t DEFAULT 'o', b text COLLATE ci, p pair);
CREATE VIEW v AS SELECT b, d, max(b) OVER () AS last, d || 'x' AS longer FROM t;
CREATE MATERIALIZED VIEW m AS SELECT max(b) AS b, min(d) AS d FROM t;
CREATE FUNCTION join_texts(state text, value text) RETURNS text LANGUAGE sql IMMUTABLE AS 'SELECT coalesce($1 || $2, $2)';
CREATE AGGREGATE joined(text) (SFUNC = join_texts, STYPE = text); CREATE VIEW w AS SELECT joined(b) AS b FROM t;
