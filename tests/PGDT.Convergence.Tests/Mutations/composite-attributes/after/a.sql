CREATE TYPE c AS (a int, b text, d varchar(5) COLLATE "C", e numeric(5, 2), "New" text COLLATE "C");
COMMENT ON COLUMN c."New" IS 'n';
CREATE TABLE t (id int, c c, l c[], CHECK ((c).a > 0), CHECK ((c).e > 1));
CREATE INDEX i ON t (((c).a));
