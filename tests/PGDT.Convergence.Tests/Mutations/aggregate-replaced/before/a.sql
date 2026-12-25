CREATE SCHEMA app;
CREATE TABLE app.t (a int, b text);
CREATE FUNCTION app.add(int, int) RETURNS int LANGUAGE sql IMMUTABLE AS 'SELECT $1 + $2';
CREATE AGGREGATE app.total(int) (SFUNC = app.add, STYPE = int, INITCOND = 0);
CREATE AGGREGATE app.states(int) (SFUNC = int4_sum, STYPE = bigint);
CREATE VIEW app.totals AS SELECT b, app.total(a) AS total, app.states(a) AS states FROM app.t GROUP BY b;
CREATE VIEW app.over AS SELECT max(total) AS total FROM app.totals;
GRANT EXECUTE ON FUNCTION app.states(int) TO app_reader; GRANT SELECT ON app.totals TO app_reader;
