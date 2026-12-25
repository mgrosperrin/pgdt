CREATE TYPE e AS ENUM ('a', 'b', 'c', 'd', 'e', 'it''s');
CREATE TYPE one AS ENUM ('x', 'y');
CREATE TABLE t (a e DEFAULT 'a', b e NOT NULL DEFAULT 'e', c one DEFAULT 'y', CHECK (a <> 'it''s'), CHECK (a <> 'c' OR b = 'e'));
CREATE INDEX i ON t (a) WHERE a = 'c';
