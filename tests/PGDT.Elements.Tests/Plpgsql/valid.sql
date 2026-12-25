--- SELECT app.f(1)
CREATE FUNCTION app.f(customer int) RETURNS numeric LANGUAGE plpgsql STABLE AS $$
DECLARE
    result numeric;
BEGIN
    SELECT sum(total) INTO result FROM app.orders WHERE customer_id = customer;
    RETURN coalesce(result, 0);
END;
$$;
--- SELECT app.f(1), app.f(2)
CREATE FUNCTION app.f(p_id int) RETURNS text LANGUAGE plpgsql AS $$
DECLARE
    v_customer app.customer%ROWTYPE;
    v_name app.customer.name%TYPE := 'nobody';
BEGIN
    SELECT * INTO STRICT v_customer FROM app.customer WHERE id = p_id;
    IF v_customer.email IS NULL THEN
        RETURN v_name || v_customer.name;
    END IF;
    RETURN v_customer.email || (v_customer.address).city;
EXCEPTION
    WHEN no_data_found THEN
        RAISE NOTICE 'no customer %, %', p_id, SQLERRM USING ERRCODE = SQLSTATE;
        RETURN NULL;
END;
$$;
--- SELECT * FROM app.f('2000-01-01')
CREATE FUNCTION app.f(since date) RETURNS TABLE (customer text, orders bigint, amount numeric) LANGUAGE plpgsql AS $$
BEGIN
    RETURN QUERY
        SELECT c.name, count(o.id), app.add_tax(coalesce(sum(o.total), 0))
        FROM app.customer c LEFT JOIN app.orders o ON o.customer_id = c.id AND o.ordered_on >= since
        GROUP BY c.id
        ORDER BY 1;
END;
$$;
--- SELECT app.f()
CREATE FUNCTION app.f() RETURNS int LANGUAGE plpgsql AS $$
DECLARE
    r record;
    n int := 0;
BEGIN
    FOR r IN SELECT o.id, o.total AS amount, c.name FROM app.orders o JOIN app.customer c ON c.id = o.customer_id LOOP
        CONTINUE WHEN r.amount < 15;
        RAISE DEBUG 'order % of %: %', r.id, r.name, r.amount;
        n := n + 1;
    END LOOP;
    RETURN n;
END;
$$;
--- SELECT app.f(1); SELECT app.f(9)
CREATE FUNCTION app.f(p_order int) RETURNS boolean LANGUAGE plpgsql AS $$
BEGIN
    UPDATE app.orders SET status = 'paid' WHERE id = p_order AND status = 'sent';
    IF NOT FOUND THEN
        RETURN false;
    END IF;
    INSERT INTO app.audit (table_name, operation, new_row) SELECT 'orders', 'pay', to_jsonb(o) FROM app.orders o WHERE o.id = p_order;
    RETURN true;
END;
$$;
--- SELECT app.f('invoice'), app.f('new')
CREATE FUNCTION app.f(p_name text) RETURNS bigint LANGUAGE plpgsql AS $$
DECLARE
    v_value bigint;
BEGIN
    LOOP
        UPDATE app.counter SET value = value + 1 WHERE name = p_name RETURNING value INTO v_value;
        EXIT WHEN FOUND;
        BEGIN
            INSERT INTO app.counter (name, value) VALUES (p_name, 1) RETURNING value INTO v_value;
            EXIT;
        EXCEPTION WHEN unique_violation THEN
            NULL;
        END;
    END LOOP;
    RETURN v_value;
END;
$$;
--- SELECT app.f('invoice')
CREATE FUNCTION app.f(p_name text) RETURNS bigint LANGUAGE plpgsql AS $$
DECLARE v bigint;
BEGIN
    INSERT INTO app.counter AS c (name, value) VALUES (p_name, 1)
    ON CONFLICT (name) DO UPDATE SET value = c.value + excluded.value
    RETURNING c.value INTO v;
    RETURN v;
END $$;
--- SELECT app.f(3)
CREATE FUNCTION app.f(p_node int) RETURNS text LANGUAGE plpgsql AS $$
DECLARE
    path text;
BEGIN
    WITH RECURSIVE up AS (
        SELECT id, parent, label, 1 AS depth FROM app.node WHERE id = p_node
        UNION ALL
        SELECT n.id, n.parent, n.label, up.depth + 1 FROM app.node n JOIN up ON up.parent = n.id
    )
    SELECT string_agg(label, '/' ORDER BY depth DESC) INTO path FROM up;
    RETURN path;
END;
$$;
--- SELECT * FROM app.f(1)
CREATE FUNCTION app.f(root int) RETURNS SETOF app.node LANGUAGE plpgsql AS $$
DECLARE
    child app.node;
BEGIN
    RETURN QUERY SELECT * FROM app.node WHERE id = root;
    FOR child IN SELECT * FROM app.node WHERE parent = root LOOP
        RETURN QUERY SELECT * FROM app.f(child.id);
    END LOOP;
    RETURN;
END;
$$;
--- UPDATE app.customer SET name = 'Eve' WHERE id = 1
CREATE FUNCTION app.f() RETURNS trigger LANGUAGE plpgsql AS $$
BEGIN
    IF NEW.name IS DISTINCT FROM OLD.name THEN
        NEW.updated_at := clock_timestamp();
    END IF;
    RETURN NEW;
END;
$$;
CREATE TRIGGER t BEFORE UPDATE ON app.customer FOR EACH ROW EXECUTE FUNCTION app.f();
--- INSERT INTO app.node VALUES (9); UPDATE app.node SET label = 'x'; DELETE FROM app.node WHERE id = 9
CREATE FUNCTION app.f() RETURNS trigger LANGUAGE plpgsql SECURITY DEFINER AS $$
DECLARE
    v_old jsonb;
    v_new jsonb;
BEGIN
    IF TG_OP IN ('UPDATE', 'DELETE') THEN v_old := to_jsonb(OLD); END IF;
    IF TG_OP IN ('UPDATE', 'INSERT') THEN v_new := to_jsonb(NEW.*); END IF;
    INSERT INTO app.audit (table_name, operation, old_row, new_row)
    VALUES (TG_TABLE_SCHEMA || '.' || TG_TABLE_NAME, lower(TG_OP), v_old, v_new);
    RETURN coalesce(NEW, OLD);
END;
$$;
CREATE TRIGGER t AFTER INSERT OR UPDATE OR DELETE ON app.node FOR EACH ROW EXECUTE FUNCTION app.f();
--- INSERT INTO app.node VALUES (9, 1, 'x'); UPDATE app.customer SET email = 'x'
CREATE FUNCTION app.f() RETURNS trigger LANGUAGE plpgsql AS $$
BEGIN
    IF TG_TABLE_NAME = 'node' THEN
        NEW.label := upper(NEW.label);
    ELSIF TG_TABLE_NAME = 'customer' THEN
        NEW.email := lower(NEW.email);
    END IF;
    RETURN NEW;
END;
$$;
CREATE TRIGGER t BEFORE INSERT ON app.node FOR EACH ROW EXECUTE FUNCTION app.f();
CREATE TRIGGER t BEFORE UPDATE ON app.customer FOR EACH ROW EXECUTE FUNCTION app.f();
--- UPDATE app.orders SET total = 5
CREATE FUNCTION app.f() RETURNS trigger LANGUAGE plpgsql AS $$
BEGIN
    UPDATE app.customer c SET balance = c.balance + d.delta
    FROM (SELECT n.customer_id, sum(n.total - o.total) AS delta FROM new_rows n JOIN old_rows o USING (id) GROUP BY n.customer_id) d
    WHERE c.id = d.customer_id;
    RETURN NULL;
END;
$$;
CREATE TRIGGER t AFTER UPDATE ON app.orders REFERENCING OLD TABLE AS old_rows NEW TABLE AS new_rows FOR EACH STATEMENT EXECUTE FUNCTION app.f();
--- SELECT app.f(1)
CREATE FUNCTION app.f(p int) RETURNS bigint LANGUAGE plpgsql AS $$
DECLARE n bigint;
BEGIN
    CREATE TEMP TABLE chosen ON COMMIT DROP AS SELECT id AS order_id, total FROM app.orders WHERE customer_id = p;
    CREATE INDEX ON chosen (order_id);
    ANALYZE chosen;
    SELECT count(*) INTO n FROM chosen JOIN app.order_line USING (order_id) WHERE chosen.total > 1;
    DROP TABLE chosen;
    RETURN n;
END;
$$;
--- SELECT app.f('orders'); SELECT app.f('node')
CREATE FUNCTION app.f(p_table text) RETURNS bigint LANGUAGE plpgsql AS $$
DECLARE
    n bigint;
    r record;
BEGIN
    EXECUTE format('SELECT count(*) FROM app.%I', p_table) INTO n;
    FOR r IN EXECUTE format('SELECT to_jsonb(t) AS doc FROM app.%I t LIMIT $1', p_table) USING 1 LOOP
        RAISE DEBUG '%', r.doc ->> 'id';
    END LOOP;
    EXECUTE 'SELECT 1 AS x' INTO r;
    RETURN n + r.x;
END;
$$;
--- SELECT app.f()
CREATE FUNCTION app.f() RETURNS numeric LANGUAGE plpgsql AS $$
DECLARE
    c CURSOR (wanted app.status) FOR SELECT id, total FROM app.orders WHERE status = wanted FOR UPDATE;
    r record;
    amount numeric := 0;
BEGIN
    OPEN c('draft');
    LOOP
        FETCH c INTO r;
        EXIT WHEN NOT FOUND;
        amount := amount + r.total;
        UPDATE app.orders SET total = r.total + 1 WHERE CURRENT OF c;
    END LOOP;
    CLOSE c;
    FOR o IN c(wanted := 'paid') LOOP
        amount := amount + o.total;
    END LOOP;
    RETURN amount;
END;
$$;
--- SELECT app.f()
CREATE FUNCTION app.f() RETURNS refcursor LANGUAGE plpgsql AS $$
DECLARE
    c refcursor := 'orders_cursor';
    x int;
    y text;
BEGIN
    OPEN c FOR SELECT id, product FROM app.orders JOIN app.order_line ON order_id = id ORDER BY id;
    FETCH c INTO x, y;
    MOVE NEXT FROM c;
    RETURN c;
END;
$$;
--- SELECT app.f(ARRAY['a', 'z'])
CREATE FUNCTION app.f(wanted text[]) RETURNS text[] LANGUAGE plpgsql AS $$
DECLARE
    tag text;
    found_tags text[] := '{}';
BEGIN
    FOREACH tag IN ARRAY wanted LOOP
        IF EXISTS (SELECT FROM app.orders o WHERE tag = ANY (o.tags)) THEN
            found_tags := found_tags || tag;
            found_tags[1] := upper(found_tags[1]);
        END IF;
    END LOOP;
    RETURN found_tags;
END;
$$;
--- SELECT app.f(5)
CREATE FUNCTION app.f(n int) RETURNS int LANGUAGE plpgsql AS $$
<<main>>
DECLARE
    i int := 100;
    total int := 0;
BEGIN
    FOR i IN REVERSE n..1 BY 2 LOOP
        total := total + i + main.i;
    END LOOP;
    <<again>>
    WHILE total > 0 LOOP
        total := total - 50;
        EXIT again WHEN total < 60;
    END LOOP;
    RETURN main.total + f.n;
END;
$$;
--- SELECT app.f(1), app.f(2)
CREATE FUNCTION app.f(p int) RETURNS text LANGUAGE plpgsql AS $$
DECLARE s app.status;
BEGIN
    s := (SELECT status FROM app.orders WHERE id = p);
    CASE s
        WHEN 'draft', 'sent' THEN RETURN 'open';
        WHEN 'paid' THEN RETURN 'closed';
        ELSE RAISE EXCEPTION 'unknown status %', s USING HINT = 'Look at app.status', ERRCODE = 'check_violation';
    END CASE;
END;
$$;
--- SELECT app.f(1)
CREATE FUNCTION app.f(p int) RETURNS app.address LANGUAGE plpgsql AS $$
DECLARE a app.address;
BEGIN
    SELECT (c.address).* INTO a FROM app.customer c WHERE c.id = p;
    a.city := upper(a.city);
    a := ROW(a.street, a.city || '!')::app.address;
    RETURN a;
END;
$$;
--- CALL app.f(1)
CREATE PROCEDURE app.f(p int) LANGUAGE plpgsql AS $$
DECLARE c int := p;
BEGIN
    CALL app.touch(c);
    PERFORM pg_catalog.pg_sleep(0), app.add_tax(12);
    PERFORM 1 FROM app.customer WHERE id = c AND updated_at IS NOT NULL;
    ASSERT FOUND, 'touched';
END;
$$;
--- SELECT app.f()
CREATE FUNCTION app.f() RETURNS int LANGUAGE plpgsql AS $$
DECLARE
    n int;
    message text;
    context text;
BEGIN
    DELETE FROM app.order_line WHERE quantity > 100;
    GET DIAGNOSTICS n = ROW_COUNT;
    BEGIN
        PERFORM 1 / n;
    EXCEPTION WHEN division_by_zero OR numeric_value_out_of_range THEN
        GET STACKED DIAGNOSTICS message = MESSAGE_TEXT, context = PG_EXCEPTION_CONTEXT;
        INSERT INTO app.audit (operation, new_row) VALUES (message, jsonb_build_object('context', context, 'state', SQLSTATE, 'n', n));
    END;
    RETURN n;
END;
$$;
--- SELECT app.f()
CREATE FUNCTION app.f() RETURNS boolean LANGUAGE plpgsql AS $$
BEGIN
    PERFORM version FROM ext.schema_version;
    RETURN true;
EXCEPTION
    WHEN undefined_table OR invalid_schema_name THEN
        RETURN false;
END;
$$;
--- SELECT app.f(1, 'x')
CREATE FUNCTION app.f(int, text) RETURNS text LANGUAGE plpgsql AS $$
DECLARE
    wanted ALIAS FOR $1;
    suffix ALIAS FOR $2;
    result text;
BEGIN
    SELECT c.name || suffix || $2 INTO result FROM app.customer c WHERE c.id = wanted;
    RETURN result;
END;
$$;
--- SELECT app.f(NULL::int), app.f('a'::text)
CREATE FUNCTION app.f(value anyelement) RETURNS text LANGUAGE plpgsql IMMUTABLE AS $$
DECLARE
    copy value%TYPE := value;
    list copy%TYPE;
BEGIN
    list := copy;
    RETURN format('%s of %s', coalesce(list::text, 'nothing'), pg_typeof(value));
END;
$$;
--- SELECT app.f()
CREATE FUNCTION app.f() RETURNS text LANGUAGE plpgsql AS $$
DECLARE
    t record;
    result text := '';
BEGIN
    FOR t IN
        SELECT n.nspname, c.relname, a.attname
        FROM pg_class c JOIN pg_namespace n ON n.oid = c.relnamespace JOIN pg_attribute a ON a.attrelid = c.oid
        WHERE n.nspname = 'app' AND a.attnum > 0 AND NOT a.attisdropped AND c.relkind = 'r'
    LOOP
        result := result || quote_ident(t.nspname) || '.' || quote_ident(t.relname) || '.' || t.attname || E'\n';
    END LOOP;
    RETURN result || (SELECT count(*) FROM information_schema.columns WHERE table_schema = 'app');
END;
$$;
--- SELECT app.f(1); SELECT app.f(9)
CREATE FUNCTION app.f(p int) RETURNS text LANGUAGE plpgsql AS $$
DECLARE
    r record;
BEGIN
    SELECT o, c.name INTO r FROM app.orders o JOIN app.customer c ON c.id = o.customer_id WHERE o.id = p;
    IF r IS NULL THEN RETURN 'none'; END IF;
    RETURN (r.o).total || r.name;
END;
$$;
--- SELECT app.f(1)
CREATE FUNCTION app.f(p int) RETURNS int LANGUAGE plpgsql AS $$
#variable_conflict use_column
DECLARE
    id int := 0;
BEGIN
    SELECT id INTO f.p FROM app.orders WHERE customer_id = p ORDER BY id DESC LIMIT 1;
    RETURN p;
END;
$$;
--- SELECT app.f('{"id": 5, "name": "Zoe"}')
CREATE FUNCTION app.f(doc jsonb) RETURNS text LANGUAGE plpgsql AS $$
DECLARE
    c app.customer;
    k text;
    v jsonb;
    names text[];
BEGIN
    c := jsonb_populate_record(NULL::app.customer, doc);
    c.balance := 0;
    INSERT INTO app.customer SELECT c.*;
    FOR k, v IN SELECT * FROM jsonb_each(doc) LOOP
        names := array_append(names, k || v::text);
    END LOOP;
    SELECT array_agg(x.key) INTO names FROM jsonb_each_text(doc) AS x WHERE x.value <> k;
    RETURN c.name || array_length(names, 1);
END;
$$;
--- SELECT * FROM app.f(2)
CREATE FUNCTION app.f(top int, OUT best text, OUT amount numeric) RETURNS SETOF record LANGUAGE plpgsql AS $$
BEGIN
    FOR best, amount IN
        SELECT ranked.name, ranked.total FROM (
            SELECT c.name, o.total, row_number() OVER w AS place FROM app.orders o JOIN app.customer c ON c.id = o.customer_id
            WINDOW w AS (PARTITION BY c.id ORDER BY o.total DESC)
        ) ranked WHERE ranked.place <= top
    LOOP
        amount := round(amount);
        RETURN NEXT;
    END LOOP;
END;
$$;
--- SELECT app.f()
CREATE FUNCTION app.f() RETURNS int LANGUAGE plpgsql SET search_path = app AS $$
DECLARE n int;
BEGIN
    MERGE INTO counter t USING (SELECT customer_id::text AS name, count(*) AS n FROM orders GROUP BY 1) s ON t.name = s.name
    WHEN MATCHED THEN UPDATE SET value = s.n
    WHEN NOT MATCHED THEN INSERT (name, value) VALUES (s.name, s.n);
    GET DIAGNOSTICS n = ROW_COUNT;
    RETURN n;
END;
$$;
--- SELECT app.f()
CREATE FUNCTION app.f() RETURNS void LANGUAGE plpgsql AS $$
BEGIN
    IF NOT EXISTS (SELECT 1 FROM pg_extension WHERE extname = 'none') THEN
        EXECUTE 'CREATE TABLE app.made (a int)';
    END IF;
    INSERT INTO app.made VALUES (1);
    TRUNCATE app.made;
    LOCK TABLE app.orders IN SHARE MODE;
END;
$$;
--- SELECT app.f(1)
CREATE FUNCTION app.f(p int) RETURNS text LANGUAGE plpgsql AS $$
DECLARE
    a record;
    b record;
BEGIN
    SELECT id, name INTO a FROM app.customer WHERE id = p;
    b := a;
    a := NULL;
    SELECT b.id AS key, x.* INTO a FROM (SELECT o.total, o.status FROM app.orders o WHERE o.customer_id = b.id LIMIT 1) x;
    RETURN a.key || a.total::text || a.status;
END;
$$;
--- INSERT INTO app.order_line VALUES (1, 9, 'x', 1, 7)
CREATE FUNCTION app.f() RETURNS trigger LANGUAGE plpgsql AS $$
DECLARE
    parent app.orders%ROWTYPE;
    factor int := TG_ARGV[0]::int;
BEGIN
    SELECT o.* INTO parent FROM app.orders o WHERE o.id = NEW.order_id FOR UPDATE;
    IF parent.status = 'paid' THEN
        RAISE EXCEPTION USING MESSAGE = format('order %s is paid', parent.id), TABLE = TG_TABLE_NAME;
    END IF;
    UPDATE app.orders SET total = total + factor * NEW.quantity * NEW.price WHERE id = NEW.order_id;
    PERFORM pg_notify('orders', json_build_object('id', NEW.order_id, 'when', TG_WHEN, 'args', TG_NARGS)::text);
    RETURN NULL;
END;
$$;
CREATE TRIGGER t AFTER INSERT ON app.order_line FOR EACH ROW WHEN (NEW.quantity > 0) EXECUTE FUNCTION app.f(1);
--- INSERT INTO app.unpaid (id, name) VALUES (1, 'x')
CREATE FUNCTION app.f() RETURNS trigger LANGUAGE plpgsql AS $$
BEGIN
    UPDATE app.customer c SET name = NEW.name FROM app.orders o WHERE o.id = NEW.id AND o.customer_id = c.id;
    RETURN NEW;
END;
$$;
CREATE TRIGGER t INSTEAD OF INSERT ON app.unpaid FOR EACH ROW EXECUTE FUNCTION app.f();
--- SELECT app.f(1)
CREATE FUNCTION app.f(p_customer int) RETURNS numeric LANGUAGE plpgsql AS $$
DECLARE
    r app.orders;
    sum numeric := 0;
BEGIN
    FOR r IN SELECT * FROM app.orders o WHERE o.customer_id = p_customer LOOP
        sum := sum + (SELECT coalesce(sum(l.quantity * l.price), r.total) FROM app.order_line l WHERE l.order_id = r.id);
    END LOOP;
    RETURN sum;
END;
$$;
--- SELECT app.f(interval '1 day')
CREATE FUNCTION app.f(age interval) RETURNS int LANGUAGE plpgsql AS $$
DECLARE
    batch CONSTANT int NOT NULL DEFAULT 100;
    removed int; total int DEFAULT 0;
BEGIN
    LOOP
        WITH old AS (SELECT a.id FROM app.audit a WHERE a.changed_at < now() - age LIMIT batch), gone AS (DELETE FROM app.audit USING old WHERE audit.id = old.id RETURNING 1)
        SELECT count(*) INTO removed FROM gone;
        total := total + removed;
        EXIT WHEN removed < batch;
    END LOOP;
    RETURN total;
END;
$$;
--- SELECT app.f('Ada')
CREATE FUNCTION app.f(p_search text) RETURNS SETOF int LANGUAGE plpgsql AS $$
BEGIN
    IF p_search ~ '^[0-9]+$' THEN
        RETURN QUERY SELECT id FROM app.customer WHERE id = p_search::int;
    ELSE
        RETURN QUERY EXECUTE 'SELECT id FROM app.customer WHERE name ILIKE $1' USING p_search || '%';
    END IF;
    IF NOT FOUND THEN
        RETURN NEXT -1;
    END IF;
END;
$$;
--- SELECT app.f()
CREATE FUNCTION app.f() RETURNS text LANGUAGE plpgsql AS $$
DECLARE
    "Upper Case" text := 'x';
    first_row record;
BEGIN
    SELECT 1 AS "Some Column", now()::date AS today INTO first_row;
    RETURN "Upper Case" || first_row."Some Column" || extract(year FROM first_row.today);
END;
$$;
--- SELECT app.f(2024)
CREATE FUNCTION app.f(y int) RETURNS TABLE (month date, total numeric) LANGUAGE plpgsql AS $$
DECLARE
    m int;
BEGIN
    FOR m IN 1..12 LOOP
        month := make_date(y, m, 1);
        SELECT sum(o.total) INTO total FROM app.orders o WHERE o.ordered_on >= month AND o.ordered_on < month + interval '1 month';
        RETURN NEXT;
    END LOOP;
END;
$$;
--- SELECT app.f(1)
CREATE FUNCTION app.f(p int) RETURNS void LANGUAGE plpgsql AS $$
DECLARE
    line record;
BEGIN
    SELECT l.*, o.status INTO line FROM app.order_line l JOIN app.orders o ON o.id = l.order_id WHERE o.id = p LIMIT 1;
    IF line.quantity > 1 AND line.status <> 'paid' THEN
        INSERT INTO app.order_line (order_id, line, product, quantity, price)
        SELECT line.order_id, line.line + 1, line.product, 1, line.price;
        UPDATE app.order_line SET quantity = quantity - 1 WHERE order_id = line.order_id AND order_line.line = line.line;
    END IF;
END;
$$;
--- SELECT app.f()
CREATE FUNCTION app.f() RETURNS bigint LANGUAGE plpgsql AS $$
DECLARE n bigint; x record;
BEGIN
    SELECT count(DISTINCT u.name) FILTER (WHERE u.total > 1) INTO n FROM app.unpaid u, LATERAL (SELECT u.id + 1 AS next) l WHERE l.next > 0;
    FOR x IN VALUES (1, 'a'), (2, 'b') LOOP
        n := n + x.column1 + length(x.column2);
    END LOOP;
    FOR x IN DELETE FROM app.counter RETURNING name, value LOOP
        n := n + x.value;
    END LOOP;
    RETURN n;
END;
$$;
--- SELECT app.f()
CREATE FUNCTION app.f() RETURNS text LANGUAGE plpgsql AS $$
DECLARE
    c CURSOR FOR SELECT name FROM app.customer;
    v int := (SELECT max(id) FROM app.customer);
    id int := 1;
    name text;
    ids int[] := ARRAY(SELECT o.id FROM app.orders o);
BEGIN
    OPEN c;
    FETCH c INTO name;
    CLOSE c;
    RETURN name || v || id;
END;
$$;
--- SELECT app.f()
CREATE FUNCTION app.f() RETURNS bigint LANGUAGE plpgsql AS $$
BEGIN
    SET LOCAL search_path = app;
    RETURN (SELECT count(*) FROM orders);
END;
$$;
--- SELECT app.f()
CREATE FUNCTION app.f() RETURNS bigint LANGUAGE plpgsql AS $$
BEGIN
    PERFORM set_config('search_path', 'app', true);
    RETURN (SELECT count(*) FROM orders);
END;
$$;
--- SELECT app.f()
CREATE FUNCTION app.f() RETURNS int LANGUAGE plpgsql AS $$
BEGIN
    PERFORM nothing FROM app.customer;
    RETURN 1;
EXCEPTION WHEN sqlstate '42703' THEN
    RETURN 0;
END;
$$;
--- SELECT app.f()
CREATE FUNCTION app.f() RETURNS int LANGUAGE plpgsql AS $$
DECLARE
    n text := 'basket';
    v int;
BEGIN
    EXECUTE format('CREATE TEMPORARY TABLE %I (zz int)', n);
    SELECT zz INTO v FROM basket;
    RETURN v;
END;
$$;
--- SELECT app.f()
CREATE FUNCTION app.f() RETURNS int LANGUAGE plpgsql AS $$
DECLARE
    r app.customer%ROWTYPE;
    a app.customer.address%TYPE;
    o record;
    n app.orders.total%TYPE := 1.5;
BEGIN
    r.id := 1;
    a.street := 'x';
    SELECT 2, 'y' INTO r.id, a.city;
    SELECT 1 AS one, 2 AS two INTO o;
    SELECT 3 INTO o.two;
    n := n + 1;
    RETURN r.id + o.two + n;
END;
$$;
--- SELECT app.f(1)
CREATE FUNCTION app.f(k int) RETURNS int LANGUAGE plpgsql AS 'BEGIN RETURN f.k; END';
