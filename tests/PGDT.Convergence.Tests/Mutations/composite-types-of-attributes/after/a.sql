CREATE TYPE free AS (a bigint, b text COLLATE "C");
CREATE TYPE used AS (a bigint, b varchar(9), c varchar(6));
CREATE TABLE t (u used, l used[], d used DEFAULT ROW(1, 'x', 'y'), CHECK ((u).a > 0));
CREATE INDEX i ON t (((u).a));
