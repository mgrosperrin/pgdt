CREATE TABLE t (a bigint, c int);
CREATE FUNCTION f(k int) RETURNS bigint LANGUAGE sql BEGIN ATOMIC SELECT count(*) FROM t WHERE a = k; END;
