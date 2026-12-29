CREATE TYPE mood AS ENUM ('fine');
CREATE FUNCTION add(state int[], value int[]) RETURNS int[] LANGUAGE sql IMMUTABLE AS 'SELECT $1 || $2';
CREATE FUNCTION keep(state int, value mood[]) RETURNS int LANGUAGE sql IMMUTABLE AS 'SELECT $1';
CREATE FUNCTION size(int[]) RETURNS int LANGUAGE sql IMMUTABLE AS 'SELECT cardinality($1)'; CREATE FUNCTION names(int[]) RETURNS text LANGUAGE sql IMMUTABLE AS 'SELECT $1::text';
CREATE FUNCTION other(int) RETURNS text LANGUAGE sql IMMUTABLE AS 'SELECT $1::text';
CREATE AGGREGATE s(int[]) (SFUNC = add, STYPE = int[], FINALFUNC = names); CREATE AGGREGATE moods(mood[]) (SFUNC = keep, STYPE = int, FINALFUNC = other);
