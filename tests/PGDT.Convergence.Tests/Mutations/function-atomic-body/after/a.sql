CREATE TABLE t (a int, b int);
CREATE FUNCTION f(k int) RETURNS bigint LANGUAGE sql BEGIN ATOMIC SELECT count(*) FROM t WHERE b = k; END;
