CREATE TYPE c AS (a int, b text, "Gone" date, d varchar(5) COLLATE "C");
CREATE TABLE t (id int, c c, l c[], CHECK ((c).a > 0));
CREATE INDEX i ON t (((c).a));
