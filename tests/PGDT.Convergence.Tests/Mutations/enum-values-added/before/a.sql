CREATE TYPE e AS ENUM ('b', 'd');
CREATE TYPE one AS ENUM ();
CREATE TABLE t (a e DEFAULT 'b', CHECK (a <> 'd'));
