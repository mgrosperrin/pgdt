CREATE SEQUENCE s1;
CREATE SEQUENCE s2;
CREATE TABLE t (
    a float8 DEFAULT 1, b text DEFAULT upper('a'), c jsonb DEFAULT '{"a": 1, "b": 2}', d int DEFAULT nextval('s1'), e int DEFAULT nextval('s1'),
    f date DEFAULT '2020-01-01', g int DEFAULT 1, h text DEFAULT 'x', i oid DEFAULT 'pg_class'::regclass);
