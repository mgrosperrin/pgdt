-- Deployment script of PGDT 1.2.3
-- Source: Shop 1.0.0, PostgreSQL 18
-- Target: db:5432/shop DROP TABLE x;, PostgreSQL 17.2
-- Steps: 11
-- Variables: Name, Secret
-- Run it with: psql -v ON_ERROR_STOP=1 -f <this file>

-- pgdt: Prepare the session
SET client_encoding = 'UTF8';
SET standard_conforming_strings = on;

-- pgdt: Check that the roles exist
BEGIN;
DO $pgdt$
DECLARE
  missing text;
BEGIN
  SELECT pg_catalog.string_agg(r.name, ', ' ORDER BY r.name COLLATE pg_catalog."C") INTO missing
  FROM pg_catalog.unnest(ARRAY['app owner', 'bob''s']::pg_catalog.text[]) AS r (name)
  WHERE NOT EXISTS (SELECT FROM pg_catalog.pg_roles p WHERE p.rolname = r.name);
  IF missing IS NOT NULL THEN
    RAISE EXCEPTION USING MESSAGE = 'pgdt: these roles do not exist, and PGDT never creates a role: ' || missing;
  END IF;
END
$pgdt$;

-- pgdt: step 1/11: Run the pre-deployment script scripts/before.sql
-- Before.
SELECT 'x y';

SELECT 'hunter2' -- no semicolon
;

-- pgdt: Stop if step 4 would destroy data
DO $pgdt$
BEGIN
  IF true THEN
    RAISE EXCEPTION USING MESSAGE = 'pgdt: step 4 would destroy data. All rows of app.customers are lost.',
      HINT = 'Save the data, or set the option blockOnPossibleDataLoss to false.';
  END IF;
END
$pgdt$;

-- pgdt: step 2/11: Drop the foreign key app.orders.fk
-- It needs the table app.customers, which is dropped or changed.
ALTER TABLE "app"."orders" DROP CONSTRAINT "fk";

-- pgdt: step 3/11: Drop the view app.names
-- It needs the table app.customers, which is dropped or changed.
DROP VIEW "app"."names";

-- pgdt: step 4/11: Drop the table app.customers
-- PostgreSQL cannot change the partition key of an existing table.
DROP TABLE "app"."customers";

-- pgdt: step 5/11: Create the routine app.f()
CREATE FUNCTION "app"."f"() RETURNS text LANGUAGE sql AS $toy$SELECT 'it''s'$toy$;

-- pgdt: step 6/11: Create the table app.customers
-- PostgreSQL cannot change the partition key of an existing table.
CREATE TABLE "app"."customers" ("id" integer) PARTITION BY RANGE ("id");

-- pgdt: step 7/11: Change the column app.orders.customer
ALTER TABLE "app"."orders" ALTER COLUMN "customer" TYPE bigint;

-- pgdt: step 8/11: Create the column app.orders.note
ALTER TABLE "app"."orders" ADD COLUMN "note" text;

-- pgdt: step 9/11: Create the view app.names
-- It needs the table app.customers, which is dropped or changed.
CREATE VIEW "app"."names" AS SELECT id FROM app.customers;

-- pgdt: step 10/11: Create the foreign key app.orders.fk
-- It needs the table app.customers, which is dropped or changed.
ALTER TABLE "app"."orders" ADD CONSTRAINT "fk" FOREIGN KEY ("customer") REFERENCES "app"."customers";

-- pgdt: step 11/11: Run the post-deployment script scripts/after.sql
-- Nothing yet.
COMMIT;
