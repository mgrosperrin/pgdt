CREATE TYPE floatrange AS RANGE (SUBTYPE = float8, SUBTYPE_DIFF = float8mi);
CREATE TYPE hours AS RANGE (SUBTYPE = time, MULTIRANGE_TYPE_NAME = all_hours);
CREATE TABLE t (a floatrange, b floatmultirange, h hours, m all_hours, l floatrange[],
    d floatrange DEFAULT floatrange(1, 2), e floatrange DEFAULT '[1,2)', f floatmultirange DEFAULT floatmultirange(floatrange(1, 2)), g floatmultirange DEFAULT '{}',
    CHECK (a && floatrange(0, 9, '[]')), CHECK (lower(a) > 0), CHECK (upper(h) <= '18:00'), CHECK (a @> 1.5::float8), CHECK (NOT isempty(b)),
    EXCLUDE USING gist (a WITH &&));
CREATE INDEX i ON t USING gist (a, b);
CREATE INDEX j ON t (a, h);
