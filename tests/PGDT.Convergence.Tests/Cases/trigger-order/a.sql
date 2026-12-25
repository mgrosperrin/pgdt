CREATE SCHEMA app;
CREATE SCHEMA audit;
CREATE TRIGGER a AFTER INSERT OR UPDATE OR DELETE ON app.customer FOR EACH ROW EXECUTE FUNCTION audit.log('customer');
CREATE FUNCTION audit.log() RETURNS trigger LANGUAGE plpgsql SECURITY DEFINER SET search_path = '' AS $$
BEGIN
    INSERT INTO audit.entry (operation, table_name, data)
    VALUES (tg_op, tg_argv[0], CASE WHEN tg_op = 'DELETE' THEN to_jsonb(old) ELSE to_jsonb(new) END);
    RETURN NULL;
END;
$$;
CREATE TABLE audit.entry (id bigint GENERATED ALWAYS AS IDENTITY, at timestamptz DEFAULT now(), operation text, table_name text, data jsonb);
CREATE TABLE app.customer (id int PRIMARY KEY, name text, search tsvector, updated_at timestamptz);
CREATE FUNCTION app.touch() RETURNS trigger LANGUAGE plpgsql AS 'BEGIN new.updated_at := now(); RETURN new; END';
CREATE TRIGGER touch BEFORE UPDATE ON app.customer FOR EACH ROW WHEN (old.* IS DISTINCT FROM new.*) EXECUTE FUNCTION app.touch();
CREATE TRIGGER search BEFORE INSERT OR UPDATE ON app.customer FOR EACH ROW EXECUTE FUNCTION tsvector_update_trigger(search, 'pg_catalog.english', name);
