CREATE SCHEMA app;
CREATE TABLE app.t (a int);
CREATE FUNCTION f() RETURNS bigint LANGUAGE sql SET search_path = app AS 'SELECT count(*) FROM t';
