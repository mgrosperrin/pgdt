CREATE FUNCTION public.time_difference(a time, b time) RETURNS float8 LANGUAGE sql IMMUTABLE STRICT RETURN extract(epoch FROM a - b) / 60;
CREATE FUNCTION public.renamed(x time, y time) RETURNS float8 LANGUAGE sql IMMUTABLE STRICT RETURN extract(epoch FROM x - y);
CREATE TYPE public.hours AS RANGE (SUBTYPE = time, SUBTYPE_DIFF = public.renamed);
CREATE TYPE public.others AS RANGE (SUBTYPE = time, SUBTYPE_DIFF = public.time_difference);
CREATE TABLE public.shops (id int, opened hours);
