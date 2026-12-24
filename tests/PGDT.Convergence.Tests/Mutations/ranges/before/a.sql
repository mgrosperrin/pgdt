CREATE TYPE subtype AS RANGE (SUBTYPE = int);
CREATE TYPE class AS RANGE (SUBTYPE = text);
CREATE TYPE collation_of AS RANGE (SUBTYPE = text);
CREATE TYPE difference AS RANGE (SUBTYPE = float8);
CREATE TYPE multi AS RANGE (SUBTYPE = time);
CREATE TYPE unused AS RANGE (SUBTYPE = int);
CREATE TABLE t (a subtype DEFAULT subtype(1, 2), b class, c collation_of[], d difference, e multi, f multi_multirange DEFAULT '{}', g subtype_multirange, CHECK (a <> 'empty'), CHECK (lower(a) > 0));
CREATE INDEX i ON t USING gist (a, d);
