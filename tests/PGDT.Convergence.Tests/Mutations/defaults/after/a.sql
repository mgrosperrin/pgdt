CREATE SEQUENCE s2;
CREATE TABLE t (
    a float8 DEFAULT random(), b text DEFAULT 'A', c jsonb DEFAULT '{"b":2, "a":3}', d int DEFAULT nextval('s2'), e int DEFAULT 1,
    f date DEFAULT CURRENT_DATE, g int DEFAULT 1 + 1, h text DEFAULT 'x' || 'y', i oid DEFAULT 'pg_type'::regclass);
