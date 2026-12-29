CREATE TABLE t (a int, b text);
CREATE FUNCTION r1() RETURNS TABLE (o int, n int, w t) LANGUAGE sql BEGIN ATOMIC
    UPDATE t SET a = a + 1 RETURNING old.a, new.a, old;
END;
CREATE FUNCTION r2() RETURNS SETOF int LANGUAGE sql BEGIN ATOMIC
    UPDATE t SET a = a + 1 RETURNING WITH (OLD AS before, NEW AS after) after.a - before.a;
END;
