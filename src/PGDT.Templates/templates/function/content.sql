CREATE FUNCTION {{schema:identifier}}.{{name:identifier}}(first integer, second integer DEFAULT 1)
RETURNS integer
LANGUAGE sql
IMMUTABLE
RETURN first + second;
