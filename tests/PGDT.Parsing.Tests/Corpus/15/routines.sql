CREATE FUNCTION app.one() RETURNS int LANGUAGE sql AS 'SELECT 1';
CREATE OR REPLACE FUNCTION app.add(a int, b int DEFAULT 1) RETURNS int LANGUAGE sql IMMUTABLE STRICT PARALLEL SAFE LEAKPROOF COST 10 AS $$ SELECT a + b; $$;
CREATE FUNCTION app.atomic(a int) RETURNS int LANGUAGE sql BEGIN ATOMIC SELECT a; SELECT CASE WHEN a > 1 THEN (SELECT 1) ELSE 2 END; END;
CREATE FUNCTION app.returns_expression(a int) RETURNS int RETURN a + 1;
CREATE FUNCTION app.table_function(VARIADIC names text[]) RETURNS TABLE (id bigint, name text) LANGUAGE sql STABLE ROWS 50 AS $body$ SELECT id, name FROM app.customers WHERE name = ANY (names); $body$;
CREATE FUNCTION app.set_function(INOUT a int, OUT b text, IN c app.status = 'new') RETURNS SETOF record LANGUAGE plpgsql SECURITY DEFINER SET search_path = app, pg_temp SET work_mem TO '64MB' AS $$
DECLARE
    v app.status := 'new';
BEGIN
    a := a + 1; b := 'x';
    RETURN NEXT;
END
$$;
CREATE FUNCTION app.c_function(internal) RETURNS internal LANGUAGE c SUPPORT app.support AS '$libdir/lib', 'symbol';
CREATE FUNCTION app.polymorphic(a anyelement, b anyarray) RETURNS anyelement LANGUAGE sql CALLED ON NULL INPUT WINDOW AS 'SELECT a';
CREATE FUNCTION app.typed(a app.orders.id%TYPE) RETURNS SETOF app.orders LANGUAGE sql AS 'SELECT * FROM app.orders WHERE id = a';
CREATE PROCEDURE app.proc(IN a int, INOUT b text DEFAULT NULL, OUT c int) LANGUAGE plpgsql AS $$ BEGIN COMMIT; c := 1; END $$;
CREATE PROCEDURE app.atomic_proc() BEGIN ATOMIC INSERT INTO app.customers (name) VALUES ('a;b'); DELETE FROM app.orders; END;
COMMENT ON FUNCTION app.add(int, int) IS 'adds';
COMMENT ON PROCEDURE app.proc(int, text) IS 'does';
ALTER FUNCTION app.add(int, int) OWNER TO app_owner;
ALTER PROCEDURE app.proc(int, text) OWNER TO app_owner;
ALTER ROUTINE app.add(int, int) SET search_path TO app;
CREATE AGGREGATE app.total(int) (SFUNC = int4pl, STYPE = int, INITCOND = '0', COMBINEFUNC = int4pl, PARALLEL = SAFE);
CREATE AGGREGATE app.ordered(float8 ORDER BY anyelement) (SFUNC = ordered_set_transition, STYPE = internal, FINALFUNC = percentile_disc_final, FINALFUNC_EXTRA);
COMMENT ON AGGREGATE app.total(int) IS 'sum';
