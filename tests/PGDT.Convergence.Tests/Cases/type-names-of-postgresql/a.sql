CREATE TYPE date AS ENUM ('today');
CREATE DOMAIN text AS pg_catalog.text;
CREATE TYPE "Upper Case" AS ENUM ('a');
CREATE TYPE "select" AS (a int);
CREATE TABLE t (a public.date DEFAULT 'today', b date, c public.text, d "Upper Case" DEFAULT 'a', e "select", f "Upper Case"[]);
