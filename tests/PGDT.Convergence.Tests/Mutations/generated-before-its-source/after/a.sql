-- PostgreSQL accepts a column that reads a later one here, but not in ADD COLUMN.
CREATE TYPE e AS ENUM ('b', 'a');
CREATE TABLE t (
    id int,
    a int DEFAULT nextval('s'),
    b serial,
    d int GENERATED ALWAYS AS (z + 1) STORED,
    z int DEFAULT 3,
    y int
);
CREATE SEQUENCE s;
CREATE TABLE u (id int, g e GENERATED ALWAYS AS (CASE WHEN c THEN 'a'::e END) STORED, c boolean);
