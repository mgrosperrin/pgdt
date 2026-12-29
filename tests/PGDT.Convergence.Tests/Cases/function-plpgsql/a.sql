CREATE TABLE t (a int, b text);
CREATE TYPE mood AS ENUM ('sad', 'happy');
CREATE FUNCTION l1(k int) RETURNS text LANGUAGE plpgsql STABLE AS $$
DECLARE
    r t%ROWTYPE;
    n t.b%TYPE;
    m mood := 'sad';
    c CURSOR (x int) FOR SELECT * FROM t WHERE a = x;
BEGIN
    SELECT * INTO r FROM t WHERE a = k;
    IF NOT FOUND THEN
        RAISE EXCEPTION 'nothing for %', k USING ERRCODE = 'P0002';
    END IF;
    RETURN r.b;
END
$$;
CREATE FUNCTION l2() RETURNS trigger LANGUAGE plpgsql AS 'BEGIN NEW.b := lower(NEW.b); RETURN NEW; END';
CREATE FUNCTION l3() RETURNS event_trigger LANGUAGE plpgsql AS 'BEGIN RAISE NOTICE ''%'', tg_tag; END';
CREATE FUNCTION app.l4(VARIADIC p int[]) RETURNS SETOF int LANGUAGE plpgsql AS $$ BEGIN RETURN QUERY SELECT unnest(p); END $$;
CREATE FUNCTION app.l5(r t) RETURNS t LANGUAGE plpgsql AS $$ DECLARE v app.x; BEGIN RETURN r; END $$;
CREATE TABLE app.x (a int);
