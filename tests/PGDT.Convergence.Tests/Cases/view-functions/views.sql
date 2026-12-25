CREATE SEQUENCE app.numbers;
CREATE VIEW app.a AS SELECT nextval('app.numbers') AS n, currval('app.numbers'::regclass) AS c;
CREATE VIEW app.b AS SELECT n, n * 2 AS double FROM generate_series(1, 10) AS n;
CREATE VIEW app.c AS SELECT p.id, s.day::date AS day FROM app.people p, generate_series(p.hired::timestamp, p.hired + interval '7 days', '1 day') AS s (day);
CREATE VIEW app.d AS SELECT last_value FROM app.numbers;
