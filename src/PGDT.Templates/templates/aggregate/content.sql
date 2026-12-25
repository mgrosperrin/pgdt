-- Multiplies the values of the rows. Rows without a value count for nothing.
CREATE FUNCTION {{schema:identifier}}.{{name:identifier}}(state numeric, value numeric)
RETURNS numeric
LANGUAGE sql
IMMUTABLE
STRICT
PARALLEL SAFE
RETURN state * value;

CREATE AGGREGATE {{schema:identifier}}.{{name:identifier}}(value numeric) (
    SFUNC = {{schema:identifier}}.{{name:identifier}},
    STYPE = numeric,
    INITCOND = '1',
    COMBINEFUNC = {{schema:identifier}}.{{name:identifier}},
    PARALLEL = SAFE
);
