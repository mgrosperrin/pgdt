CREATE FUNCTION public.time_difference(a time, b time) RETURNS float8 LANGUAGE sql IMMUTABLE STRICT RETURN extract(epoch FROM a - b);
CREATE TYPE public.hours AS RANGE (SUBTYPE = time, SUBTYPE_DIFF = public.time_difference);
CREATE TABLE public.shops (id int, opened hours);
