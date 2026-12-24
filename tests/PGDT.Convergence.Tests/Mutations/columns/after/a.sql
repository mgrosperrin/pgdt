CREATE TABLE t (id bigint NOT NULL DEFAULT 0, added int DEFAULT 5, name varchar(50), flag boolean NOT NULL DEFAULT true, note text, price numeric(10,2), label text, at timestamptz NOT NULL DEFAULT now());
COMMENT ON COLUMN t.name IS 'new'; COMMENT ON COLUMN t.added IS 'more'; CREATE TABLE created (id serial, x int);
