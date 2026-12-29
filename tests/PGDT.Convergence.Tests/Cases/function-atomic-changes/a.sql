CREATE TABLE t (a integer PRIMARY KEY, b text NOT NULL, c timestamptz DEFAULT now());
CREATE TABLE u (a int, w text);
CREATE FUNCTION c1(k int, l text) RETURNS void LANGUAGE sql BEGIN ATOMIC INSERT INTO t (a, b) VALUES (k, l); END;
CREATE FUNCTION c2(k int) RETURNS void LANGUAGE sql BEGIN ATOMIC DELETE FROM t WHERE a = k; UPDATE u SET w = 'x' WHERE a = k; END;
CREATE PROCEDURE c3(k int, l text) LANGUAGE sql BEGIN ATOMIC
    INSERT INTO t AS x (a, b) VALUES (k, l) ON CONFLICT (a) DO UPDATE SET b = excluded.b WHERE x.b <> excluded.b RETURNING a;
END;
