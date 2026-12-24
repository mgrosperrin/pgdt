-- Deployment script of PGDT 1.0.0
-- Source: Shop 1.0.0, PostgreSQL 18
-- Target: db, PostgreSQL 18
-- Steps: 40
-- The first steps are committed before the others. If one of these fails, the first steps stay applied.
-- Run it with: psql -v ON_ERROR_STOP=1 -f <this file>

-- pgdt: Prepare the session
SET client_encoding = 'UTF8';
SET standard_conforming_strings = on;

-- pgdt: step 1/40: Add the value first to the enumeration app.added
BEGIN;
ALTER TYPE "app"."added" ADD VALUE 'first' BEFORE 'a';

-- pgdt: step 2/40: Add the value it's to the enumeration app.added
ALTER TYPE "app"."added" ADD VALUE 'it''s' AFTER 'b';
COMMIT;

-- pgdt: Stop if step 28 would destroy data
BEGIN;
LOCK TABLE "app"."t" IN ACCESS EXCLUSIVE MODE;
DO $pgdt$
BEGIN
  IF EXISTS (SELECT FROM "app"."t" WHERE "m" IS DISTINCT FROM NULL) THEN
    RAISE EXCEPTION USING MESSAGE = 'pgdt: step 28 would destroy data. Some values of app.t.m may not fit in the new version of app.amount.',
      HINT = 'Save the data, or set the option blockOnPossibleDataLoss to false.';
  END IF;
END
$pgdt$;

-- pgdt: Stop if step 32 would destroy data
LOCK TABLE "app"."t" IN ACCESS EXCLUSIVE MODE;
DO $pgdt$
BEGIN
  IF EXISTS (SELECT FROM "app"."t" WHERE "r"::pg_catalog.text IN ('a')) THEN
    RAISE EXCEPTION USING MESSAGE = 'pgdt: step 32 would destroy data. Some values of app.t.r may not fit in the new version of app.replaced.',
      HINT = 'Save the data, or set the option blockOnPossibleDataLoss to false.';
  END IF;
END
$pgdt$;

-- pgdt: Stop if step 34 would destroy data
LOCK TABLE "app"."t" IN ACCESS EXCLUSIVE MODE;
DO $pgdt$
BEGIN
  IF EXISTS (SELECT FROM "app"."t" WHERE "rs"::pg_catalog.text[] OPERATOR(pg_catalog.&&) ARRAY['a']::pg_catalog.text[]) THEN
    RAISE EXCEPTION USING MESSAGE = 'pgdt: step 34 would destroy data. Some values of app.t.rs may not fit in the new version of app.replaced[].',
      HINT = 'Save the data, or set the option blockOnPossibleDataLoss to false.';
  END IF;
END
$pgdt$;

-- pgdt: step 3/40: Drop the constraint app.t.not_c
-- It needs the enumeration app.replaced, which is dropped or changed.
ALTER TABLE "app"."t" DROP CONSTRAINT "not_c";

-- pgdt: step 4/40: Drop the type app.dropped
DROP TYPE "app"."dropped";

-- pgdt: step 5/40: Drop the constraint app.positive.above
ALTER DOMAIN "app"."positive" DROP CONSTRAINT "above";

-- pgdt: step 6/40: Drop the attribute app.address.number
ALTER TYPE "app"."address" DROP ATTRIBUTE "number";

-- pgdt: step 7/40: Add the attribute app.address.city
ALTER TYPE "app"."address" ADD ATTRIBUTE "city" character varying(20) COLLATE "pg_catalog"."C";

-- pgdt: step 8/40: Set the comment of the attribute app.address.city
COMMENT ON COLUMN "app"."address"."city" IS 'x';

-- pgdt: step 9/40: Rename the old version of the type app.sized to app.sized_pgdt, until nothing uses it
-- PostgreSQL cannot change this about a type in place
ALTER TYPE "app"."sized" RENAME TO "sized_pgdt";

-- pgdt: step 10/40: Create the type app.sized
CREATE TYPE "app"."sized" AS (
    "a" bigint,
    "b" text
);

-- pgdt: step 11/40: Rename the old version of the type app.amount to app.amount_pgdt, until nothing uses it
-- PostgreSQL cannot change this about a type in place
ALTER DOMAIN "app"."amount" RENAME TO "amount_pgdt";

-- pgdt: step 12/40: Create the type app.amount
CREATE DOMAIN "app"."amount" AS numeric(9,2)
    CONSTRAINT "sign" CHECK (value >= 0);

-- pgdt: step 13/40: Rename the type app.old_name to app.new_name
ALTER DOMAIN "app"."old_name" RENAME TO "new_name";

-- pgdt: step 14/40: Set the default value of the domain app.positive
ALTER DOMAIN "app"."positive" SET DEFAULT 2;

-- pgdt: step 15/40: Change whether the domain app.positive accepts NULL
ALTER DOMAIN "app"."positive" SET NOT NULL;

-- pgdt: step 16/40: Add the constraint app.positive.above, after a check of all the values
ALTER DOMAIN "app"."positive" ADD CONSTRAINT "above" CHECK (value > 1);

-- pgdt: step 17/40: Set the comment of the constraint app.positive.above
COMMENT ON CONSTRAINT "above" ON DOMAIN "app"."positive" IS 'y';

-- pgdt: step 18/40: Set the comment of the type app.added
COMMENT ON TYPE "app"."added" IS 'x';

-- pgdt: step 19/40: Rename the old version of the type app.replaced to app.replaced_pgdt, until nothing uses it
-- PostgreSQL cannot change this about a type in place
ALTER TYPE "app"."replaced" RENAME TO "replaced_pgdt";

-- pgdt: step 20/40: Create the type app.replaced
CREATE TYPE "app"."replaced" AS ENUM ('b', 'c');

-- pgdt: step 21/40: Rename the functions that make a value of the type app.span to app.span_pgdt
-- PostgreSQL cannot change this about a type in place
DO $pgdt$
DECLARE
    constructor pg_catalog.regprocedure;
BEGIN
    FOR constructor IN
        SELECT objid FROM pg_catalog.pg_depend
        WHERE classid = 'pg_catalog.pg_proc'::pg_catalog.regclass AND deptype = 'i'
            AND refclassid = 'pg_catalog.pg_type'::pg_catalog.regclass AND refobjid = '"app"."span"'::pg_catalog.regtype
    LOOP
        EXECUTE pg_catalog.format('ALTER FUNCTION %s RENAME TO %I', constructor, 'span_pgdt');
    END LOOP;
END
$pgdt$;

-- pgdt: step 22/40: Rename the functions that make a value of the type app.span_multirange to app.span_multirange_pgdt
-- PostgreSQL cannot change this about a type in place
DO $pgdt$
DECLARE
    constructor pg_catalog.regprocedure;
BEGIN
    FOR constructor IN
        SELECT objid FROM pg_catalog.pg_depend
        WHERE classid = 'pg_catalog.pg_proc'::pg_catalog.regclass AND deptype = 'i'
            AND refclassid = 'pg_catalog.pg_type'::pg_catalog.regclass AND refobjid = '"app"."span_multirange"'::pg_catalog.regtype
    LOOP
        EXECUTE pg_catalog.format('ALTER FUNCTION %s RENAME TO %I', constructor, 'span_multirange_pgdt');
    END LOOP;
END
$pgdt$;

-- pgdt: step 23/40: Rename the old version of the type app.span to app.span_pgdt, until nothing uses it
-- PostgreSQL cannot change this about a type in place
ALTER TYPE "app"."span" RENAME TO "span_pgdt";

-- pgdt: step 24/40: Rename the multirange type app.span_multirange to app.span_multirange_pgdt
-- PostgreSQL cannot change this about a type in place
ALTER TYPE "app"."span_multirange" RENAME TO "span_multirange_pgdt";

-- pgdt: step 25/40: Create the type app.span
CREATE TYPE "app"."span" AS RANGE (SUBTYPE = double precision, SUBTYPE_DIFF = "pg_catalog"."float8mi", MULTIRANGE_TYPE_NAME = "app"."spans");

-- pgdt: step 26/40: Change the default value of the column app.t.a
ALTER TABLE "app"."t" ALTER COLUMN "a" SET DEFAULT 'first';

-- pgdt: step 27/40: Remove the default value of the column app.t.m
ALTER TABLE "app"."t" ALTER COLUMN "m" DROP DEFAULT;

-- pgdt: step 28/40: Convert the column app.t.m to the new version of the type app.amount
-- The type app.amount is replaced by a new version
ALTER TABLE "app"."t" ALTER COLUMN "m" TYPE app.amount USING "m"::text::app.amount;

-- pgdt: step 29/40: Change the default value of the column app.t.m
ALTER TABLE "app"."t" ALTER COLUMN "m" SET DEFAULT 1;

-- pgdt: step 30/40: Drop the type app.amount
DROP DOMAIN "app"."amount_pgdt";

-- pgdt: step 31/40: Remove the default value of the column app.t.r
ALTER TABLE "app"."t" ALTER COLUMN "r" DROP DEFAULT;

-- pgdt: step 32/40: Convert the column app.t.r to the new version of the type app.replaced
-- The type app.replaced is replaced by a new version
ALTER TABLE "app"."t" ALTER COLUMN "r" TYPE app.replaced USING "r"::text::app.replaced;

-- pgdt: step 33/40: Change the default value of the column app.t.r
ALTER TABLE "app"."t" ALTER COLUMN "r" SET DEFAULT 'b';

-- pgdt: step 34/40: Convert the column app.t.rs to the new version of the type app.replaced[]
-- The type app.replaced[] is replaced by a new version
ALTER TABLE "app"."t" ALTER COLUMN "rs" TYPE app.replaced[] USING "rs"::text::app.replaced[];

-- pgdt: step 35/40: Drop the type app.replaced
DROP TYPE "app"."replaced_pgdt";

-- pgdt: step 36/40: Convert the column app.t.s to the new version of the type app.sized
-- The type app.sized is replaced by a new version
ALTER TABLE "app"."t" ALTER COLUMN "s" TYPE app.sized USING CASE WHEN "s" IS DISTINCT FROM NULL THEN ROW(("s")."a"::text::bigint, ("s")."b"::text::text)::app.sized END;

-- pgdt: step 37/40: Drop the type app.sized
DROP TYPE "app"."sized_pgdt";

-- pgdt: step 38/40: Convert the column app.t.sp to the new version of the type app.span
-- The type app.span is replaced by a new version
ALTER TABLE "app"."t" ALTER COLUMN "sp" TYPE app.span USING "sp"::text::app.span;

-- pgdt: step 39/40: Drop the type app.span
DROP TYPE "app"."span_pgdt";

-- pgdt: step 40/40: Create the constraint app.t.not_c
-- It needs the enumeration app.replaced, which is dropped or changed.
ALTER TABLE "app"."t" ADD CONSTRAINT "not_c" CHECK (r <> 'c');
COMMIT;
