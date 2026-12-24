-- Deployment script of PGDT 1.2.3
-- Source: Shop 1.0.0, PostgreSQL 18
-- Target: db:5432/shop DROP TABLE x;, PostgreSQL 17.2
-- Steps: 11
-- Variables: Name, Secret
-- Run it with: psql -v ON_ERROR_STOP=1 -f <this file>

-- pgdt: Prepare the session
SET client_encoding = 'UTF8';
SET standard_conforming_strings = on;
SET lock_timeout = '5s';
SET statement_timeout = '1200s';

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
COMMIT;

-- pgdt: step 1/11: Run the pre-deployment script scripts/before.sql
BEGIN;
-- Before.
SELECT 'x y';

SELECT 'hunter2' -- no semicolon
;
COMMIT;

-- pgdt: step 2/11: Drop the foreign key app.orders.fk
-- It needs the table app.customers, which is dropped or changed.
BEGIN;
ALTER TABLE "app"."orders" DROP CONSTRAINT "fk";
COMMIT;

-- pgdt: step 3/11: Drop the view app.names
-- It needs the table app.customers, which is dropped or changed.
BEGIN;
DROP VIEW "app"."names";
COMMIT;

-- pgdt: step 4/11: Drop the table app.customers
-- PostgreSQL cannot change the partition key of an existing table.
BEGIN;
DROP TABLE "app"."customers";
COMMIT;

-- pgdt: step 5/11: Create the routine app.f()
BEGIN;
CREATE FUNCTION "app"."f"() RETURNS text LANGUAGE sql AS $toy$SELECT 'it''s'$toy$;
COMMIT;

-- pgdt: step 6/11: Create the table app.customers
-- PostgreSQL cannot change the partition key of an existing table.
BEGIN;
CREATE TABLE "app"."customers" ("id" integer) PARTITION BY RANGE ("id");
COMMIT;

-- pgdt: step 7/11: Change the column app.orders.customer
BEGIN;
ALTER TABLE "app"."orders" ALTER COLUMN "customer" TYPE bigint;
COMMIT;

-- pgdt: step 8/11: Create the column app.orders.note
BEGIN;
ALTER TABLE "app"."orders" ADD COLUMN "note" text;
COMMIT;

-- pgdt: step 9/11: Create the view app.names
-- It needs the table app.customers, which is dropped or changed.
BEGIN;
CREATE VIEW "app"."names" AS SELECT id FROM app.customers;
COMMIT;

-- pgdt: step 10/11: Create the foreign key app.orders.fk
-- It needs the table app.customers, which is dropped or changed.
BEGIN;
ALTER TABLE "app"."orders" ADD CONSTRAINT "fk" FOREIGN KEY ("customer") REFERENCES "app"."customers";
COMMIT;

-- pgdt: step 11/11: Run the post-deployment script scripts/after.sql
BEGIN;
-- Nothing yet.
COMMIT;
