CREATE VIEW app.a AS SELECT id + 1 AS id, mail, (price).amount, (price).currency AS money, code, v || 'x' AS v, ts, n * 2 AS n, list[1] AS item, lower(spans) AS low FROM app.t;
CREATE VIEW other.b AS SELECT mail = 'a@b' AS same, mail LIKE 'a%' AS starts, code = 'a' AS code, v IN ('a', 'b') AS v, ts > '2020-01-01' AS recent, price FROM app.t WHERE v = code;
CREATE VIEW other.c AS SELECT x.whole, x.price AS again FROM (SELECT t AS whole, t.price FROM app.t) x;
CREATE TABLE other.rows (one app.a, many other.b[]);
