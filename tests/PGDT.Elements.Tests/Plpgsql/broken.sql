--- PGDT2036 42703 UPDATE app.customer SET name = 'x'
CREATE FUNCTION app.f() RETURNS trigger LANGUAGE plpgsql AS $$
BEGIN
    INSERT INTO app.counter (name) VALUES ('x') RETURNING name INTO «NEW.nothing»;
    RETURN NEW;
END;
$$;
CREATE TRIGGER t BEFORE UPDATE ON app.customer FOR EACH ROW EXECUTE FUNCTION app.f();
--- PGDT2036 42703 UPDATE app.customer SET name = 'x'
CREATE FUNCTION app.f() RETURNS trigger LANGUAGE plpgsql AS $$
BEGIN
    RAISE NOTICE '%', («NEW»).nothing;
    RETURN NEW;
END;
$$;
CREATE TRIGGER t BEFORE UPDATE ON app.customer FOR EACH ROW EXECUTE FUNCTION app.f();
--- PGDT2036 42703 SELECT app.f()
CREATE FUNCTION app.f() RETURNS int LANGUAGE plpgsql AS $$
DECLARE c app.customer%ROWTYPE;
BEGIN
    SELECT 1 INTO «c.nothing»;
    RETURN 1;
END;
$$;
--- PGDT2036 42703 SELECT app.f()
CREATE FUNCTION app.f() RETURNS int LANGUAGE plpgsql AS $$
DECLARE r record;
BEGIN
    SELECT 1 AS one INTO r;
    SELECT 2 INTO «r.two»;
    RETURN r.one;
END;
$$;
--- PGDT2071 42702 SELECT app.f()
CREATE FUNCTION app.f() RETURNS int LANGUAGE plpgsql AS $$
DECLARE
    id int := 1;
    v int := (SELECT max(«id») FROM app.customer);
BEGIN
    RETURN v;
END;
$$;
--- PGDT2014 42P01 SELECT app.f()
CREATE FUNCTION app.f() RETURNS bigint LANGUAGE plpgsql AS $$
BEGIN
    RETURN (SELECT count(*) FROM «app.order»);
END;
$$;
--- PGDT2036 42703 SELECT app.f(1)
CREATE FUNCTION app.f(p int) RETURNS text LANGUAGE plpgsql AS $$
DECLARE result text;
BEGIN
    SELECT «firstname» INTO result FROM app.customer WHERE id = p;
    RETURN result;
END;
$$;
--- PGDT2036 42703 SELECT app.f(1)
CREATE FUNCTION app.f(p int) RETURNS text LANGUAGE plpgsql AS '
BEGIN
    RETURN ''it''''s'' || (SELECT «c.surname» FROM app.customer c WHERE c.id = p);
END;
';
--- PGDT2036 42703 SELECT app.f(1)
CREATE FUNCTION app.f(p int) RETURNS text LANGUAGE plpgsql AS $$
DECLARE c app.customer%ROWTYPE;
BEGIN
    SELECT * INTO c FROM app.customer WHERE id = p;
    RETURN «c.phone»;
END;
$$;
--- PGDT2036 42703 SELECT app.f(1)
CREATE FUNCTION app.f(p int) RETURNS text LANGUAGE plpgsql AS $$
DECLARE c app.customer;
BEGIN
    «c.phone» := 'x';
    RETURN c.name;
END;
$$;
--- PGDT2036 42703 SELECT app.f()
CREATE FUNCTION app.f() RETURNS numeric LANGUAGE plpgsql AS $$
DECLARE r record; n numeric := 0;
BEGIN
    FOR r IN SELECT id, total AS amount FROM app.orders LOOP
        n := n + «r.total»;
    END LOOP;
    RETURN n;
END;
$$;
--- PGDT2036 42703 SELECT app.f()
CREATE FUNCTION app.f() RETURNS int LANGUAGE plpgsql AS $$
DECLARE counter int := 0;
BEGIN
    counter := «countr» + 1;
    RETURN counter;
END;
$$;
--- PGDT2036 42703 UPDATE app.customer SET name = 'x'
CREATE FUNCTION app.f() RETURNS trigger LANGUAGE plpgsql AS $$
BEGIN
    «NEW.modified_at» := now();
    RETURN NEW;
END;
$$;
CREATE TRIGGER t BEFORE UPDATE ON app.customer FOR EACH ROW EXECUTE FUNCTION app.f();
--- PGDT2036 42703 UPDATE app.customer SET name = 'x'
CREATE FUNCTION app.f() RETURNS trigger LANGUAGE plpgsql AS $$
BEGIN
    IF «OLD.label» = 'x' THEN
        RETURN NULL;
    END IF;
    RETURN NEW;
END;
$$;
CREATE TRIGGER t BEFORE UPDATE ON app.customer FOR EACH ROW EXECUTE FUNCTION app.f();
--- PGDT2012 42703 SELECT app.f()
CREATE FUNCTION app.f() RETURNS void LANGUAGE plpgsql AS $$
BEGIN
    INSERT INTO app.audit (table_name, «user_name») VALUES ('x', 'y');
END;
$$;
--- PGDT2012 42703 SELECT app.f()
CREATE FUNCTION app.f() RETURNS void LANGUAGE plpgsql AS $$
BEGIN
    UPDATE app.orders SET «amount» = 1;
END;
$$;
--- PGDT2061 42601 SELECT app.f()
CREATE FUNCTION app.f() RETURNS void LANGUAGE plpgsql AS $$
BEGIN
    INSERT INTO app.counter (name, value) VALUES ('x');
END;
$$;
--- PGDT2011 42883 SELECT app.f()
CREATE FUNCTION app.f() RETURNS void LANGUAGE plpgsql AS $$
BEGIN
    PERFORM «app.add_taxes»(12);
END;
$$;
--- PGDT2011 42883 SELECT app.f()
CREATE FUNCTION app.f() RETURNS numeric LANGUAGE plpgsql AS $$
BEGIN
    RETURN app.add_tax(1, 2, 3);
END;
$$;
--- PGDT2011 42883 SELECT app.f()
CREATE FUNCTION app.f() RETURNS void LANGUAGE plpgsql AS $$
BEGIN
    CALL «app.missing»(1);
END;
$$;
--- PGDT2010 42704 SELECT app.f()
CREATE FUNCTION app.f() RETURNS text LANGUAGE plpgsql AS $$
BEGIN
    RETURN 'x'::«app.state»;
END;
$$;
--- PGDT2045 42P01 SELECT app.f()
CREATE FUNCTION app.f() RETURNS bigint LANGUAGE plpgsql AS $$
DECLARE n bigint;
BEGIN
    SELECT count(*) INTO n FROM app.orders o WHERE «orders.total» > 1;
    RETURN n;
END;
$$;
--- PGDT2035 42702 SELECT app.f()
CREATE FUNCTION app.f() RETURNS bigint LANGUAGE plpgsql AS $$
DECLARE n bigint;
BEGIN
    SELECT max(«id») INTO n FROM app.orders o JOIN app.customer c ON c.id = o.customer_id;
    RETURN n;
END;
$$;
--- PGDT2034 22P02 SELECT app.f()
CREATE FUNCTION app.f() RETURNS void LANGUAGE plpgsql AS $$
BEGIN
    UPDATE app.orders SET status = 'cancelled';
END;
$$;
--- PGDT2034 22P02 SELECT app.f()
CREATE FUNCTION app.f() RETURNS bigint LANGUAGE plpgsql AS $$
BEGIN
    RETURN (SELECT count(*) FROM app.orders WHERE status = 'cancelled');
END;
$$;
--- PGDT2014 42P01 SELECT app.f()
CREATE FUNCTION app.f() RETURNS void LANGUAGE plpgsql SET search_path = '' AS $$
BEGIN
    DELETE FROM «orders»;
END;
$$;
--- PGDT2036 42703 SELECT app.f()
CREATE FUNCTION app.f() RETURNS int LANGUAGE plpgsql AS $$
DECLARE c CURSOR FOR SELECT «number» FROM app.orders; n int;
BEGIN
    OPEN c; FETCH c INTO n; CLOSE c;
    RETURN n;
END;
$$;
--- PGDT2036 42703 SELECT app.f(1)
CREATE FUNCTION app.f(p int) RETURNS text LANGUAGE plpgsql AS $$
BEGIN
    IF p > 0 THEN
        RAISE NOTICE 'value: %', «q»;
    END IF;
    RETURN 'x';
END;
$$;
--- PGDT2036 42703 SELECT app.f(1)
CREATE FUNCTION app.f(p int) RETURNS int LANGUAGE plpgsql AS $$
BEGIN
    CASE p WHEN 0, «zero» THEN RETURN 1; ELSE RETURN 2; END CASE;
END;
$$;
--- PGDT2014 42P01 SELECT app.f()
CREATE FUNCTION app.f() RETURNS SETOF int LANGUAGE plpgsql AS $$
BEGIN
    RETURN QUERY SELECT id FROM app.customer
        UNION SELECT id FROM «app.supplier»;
END;
$$;
--- PGDT2071 42702 SELECT app.f(1)
CREATE FUNCTION app.f(id int) RETURNS text LANGUAGE plpgsql AS $$
DECLARE result text;
BEGIN
    SELECT name INTO result FROM app.customer WHERE customer.id = «id»;
    RETURN result;
END;
$$;
--- PGDT2071 42702 SELECT * FROM app.f()
CREATE FUNCTION app.f() RETURNS TABLE (id int, name text) LANGUAGE plpgsql AS $$
BEGIN
    RETURN QUERY SELECT c.id, «name» FROM app.customer c;
END;
$$;
--- PGDT2071 42702 SELECT app.f('x')
CREATE FUNCTION app.f(p text) RETURNS void LANGUAGE plpgsql AS $$
DECLARE value bigint := 1;
BEGIN
    UPDATE app.counter SET value = «value» + 1 WHERE counter.name = p;
END;
$$;
--- PGDT2071 42702 SELECT app.f(1)
CREATE FUNCTION app.f(p_customer int) RETURNS numeric LANGUAGE plpgsql AS $$
DECLARE
    r app.orders;
    sum numeric := 0;
BEGIN
    FOR r IN SELECT * FROM app.orders r WHERE «r.customer_id» = p_customer LOOP
        sum := sum + (SELECT coalesce(sum(l.quantity * l.price), r.total) FROM app.order_line l WHERE l.order_id = r.id);
    END LOOP;
    RETURN sum;
END;
$$;
--- missed 42601 SELECT app.f()
CREATE FUNCTION app.f() RETURNS bigint LANGUAGE plpgsql AS $$
BEGIN
    SELECT count(*) FROM app.orders;
    RETURN 1;
END;
$$;
--- missed 42804 SELECT * FROM app.f()
CREATE FUNCTION app.f() RETURNS TABLE (n int) LANGUAGE plpgsql AS $$
BEGIN
    RETURN QUERY SELECT count(*) FROM app.orders;
END;
$$;
--- missed 42P01 SELECT app.f()
CREATE FUNCTION app.f() RETURNS void LANGUAGE plpgsql AS $$
BEGIN
    EXECUTE 'DELETE FROM app.order';
END;
$$;
--- missed 42P01 SELECT app.f()
CREATE FUNCTION app.f() RETURNS void LANGUAGE plpgsql AS $$
BEGIN
    TRUNCATE app.order;
END;
$$;
--- missed 42703 SELECT app.f()
CREATE FUNCTION app.f() RETURNS int LANGUAGE plpgsql AS $$
BEGIN
    DECLARE inside int := 1;
    BEGIN
        inside := inside + 1;
    END;
    RETURN inside;
END;
$$;
--- missed 22P02 SELECT app.f()
CREATE FUNCTION app.f() RETURNS app.status LANGUAGE plpgsql AS $$
DECLARE s app.status;
BEGIN
    s := 'cancelled';
    RETURN s;
END;
$$;
--- missed 42P01 UPDATE app.customer SET name = 'x'
CREATE FUNCTION app.f() RETURNS trigger LANGUAGE plpgsql AS $$
BEGIN
    INSERT INTO history SELECT NEW.*;
    RETURN NEW;
END;
$$;
CREATE TRIGGER t BEFORE UPDATE ON app.customer FOR EACH ROW EXECUTE FUNCTION app.f();
