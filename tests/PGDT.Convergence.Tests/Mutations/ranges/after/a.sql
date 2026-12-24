CREATE TYPE subtype AS RANGE (SUBTYPE = bigint);
CREATE TYPE class AS RANGE (SUBTYPE = text, SUBTYPE_OPCLASS = text_pattern_ops);
CREATE TYPE collation_of AS RANGE (SUBTYPE = text, COLLATION = "C");
CREATE TYPE difference AS RANGE (SUBTYPE = float8, SUBTYPE_DIFF = float8mi);
CREATE TYPE multi AS RANGE (SUBTYPE = time, MULTIRANGE_TYPE_NAME = many);
CREATE TYPE unused AS RANGE (SUBTYPE = date);
COMMENT ON TYPE multi IS 'x';
CREATE TABLE t (a subtype DEFAULT subtype(1, 2), b class, c collation_of[], d difference, e multi, f many DEFAULT '{}', g subtype_multirange, CHECK (a <> 'empty'), CHECK (lower(a) > 0));
CREATE INDEX i ON t USING gist (a, d);
