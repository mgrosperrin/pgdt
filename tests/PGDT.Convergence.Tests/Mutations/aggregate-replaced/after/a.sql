CREATE SCHEMA app;
CREATE TABLE app.t (a int, b text);
CREATE FUNCTION app.add(first int, second bigint) RETURNS int LANGUAGE sql IMMUTABLE AS 'SELECT $1 + $2::int';
CREATE FUNCTION app.add(numeric, int) RETURNS numeric LANGUAGE sql IMMUTABLE AS 'SELECT $1 + $2';
CREATE AGGREGATE app.total(int) (SFUNC = app.add, STYPE = numeric, INITCOND = 0);
CREATE AGGREGATE app.states(int) (SFUNC = int4_sum, STYPE = bigint, FINALFUNC = "numeric");
CREATE VIEW app.totals AS SELECT b, app.total(a) AS total, app.states(a) AS states FROM app.t GROUP BY b;
CREATE VIEW app.over AS SELECT max(total) AS total FROM app.totals;
GRANT EXECUTE ON FUNCTION app.states(int) TO app_reader; GRANT SELECT ON app.totals TO app_reader;
