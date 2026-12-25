-- Deployment script of PGDT 1.0.0
-- Source: Shop 1.0.0, PostgreSQL 18
-- Target: db, PostgreSQL 18
-- Steps: 13
-- Run it with: psql -v ON_ERROR_STOP=1 -f <this file>

-- pgdt: Prepare the session
SET client_encoding = 'UTF8';
SET standard_conforming_strings = on;

-- pgdt: step 1/13: Rename public.old_name() to public.new_name()
BEGIN;
ALTER FUNCTION "public"."old_name"() RENAME TO "new_name";

-- pgdt: step 2/13: Drop the view public.v
DROP VIEW "public"."v";

-- pgdt: step 3/13: Drop public.dropped()
DROP PROCEDURE "public"."dropped"();

-- pgdt: step 4/13: Drop public.replaced()
DROP FUNCTION "public"."replaced"();

-- pgdt: step 5/13: Change the attributes of public.altered()
ALTER FUNCTION "public"."altered"() IMMUTABLE STRICT SECURITY INVOKER PARALLEL SAFE COST 5 SET "search_path" TO '';

-- pgdt: step 6/13: Replace the definition of public.changed(integer, text[])
CREATE OR REPLACE FUNCTION "public"."changed"("n" integer DEFAULT 2, VARIADIC "items" text[] DEFAULT '{}')
RETURNS TABLE ("a" integer, "b" text)
LANGUAGE "plpgsql"
ROWS 5
SET "work_mem" TO '4MB'
AS $pgdt$
BEGIN
    RETURN QUERY SELECT n, 'it''s'::text;
END $pgdt$;

-- pgdt: step 7/13: Change the comment of public.changed(integer, text[])
COMMENT ON FUNCTION "public"."changed"(integer, text[]) IS 'x';

-- pgdt: step 8/13: Create public.even(integer)
SET check_function_bodies = off;
CREATE FUNCTION "public"."even"("n" integer)
RETURNS boolean
LANGUAGE "sql"
STABLE
AS $pgdt$ SELECT n = 0 OR odd(n - 1) $pgdt$;
RESET check_function_bodies;

-- pgdt: step 9/13: Create public.odd(integer)
SET search_path = "public";
CREATE FUNCTION "public"."odd"("n" integer)
RETURNS boolean
LANGUAGE "sql"
STABLE
AS $pgdt$ SELECT n <> 0 AND even(n - 1) $pgdt$;
RESET search_path;

-- pgdt: step 10/13: Create public.replaced()
CREATE FUNCTION "public"."replaced"()
RETURNS bigint
LANGUAGE "sql"
AS $pgdt$SELECT 1::bigint$pgdt$;

-- pgdt: step 11/13: Create public.added(integer)
CREATE PROCEDURE "public"."added"(INOUT "n" integer)
LANGUAGE "sql"
AS $pgdt$SELECT n + 1$pgdt$;

-- pgdt: step 12/13: Create public.first()
CREATE FUNCTION "public"."first"()
RETURNS integer
LANGUAGE "sql"
BEGIN ATOMIC
    SELECT a FROM public.t ORDER BY a LIMIT 1;
END;

-- pgdt: step 13/13: Create the view public.v
CREATE VIEW "public"."v" ("r") AS
SELECT public.replaced() AS r;
COMMIT;
