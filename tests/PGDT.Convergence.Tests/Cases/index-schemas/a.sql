CREATE SCHEMA one;
CREATE SCHEMA "Two";
CREATE TABLE one.t (a int);
CREATE TABLE "Two".t (a int);
CREATE TABLE "Two"."T t" ("A a" int, "select" text);
CREATE INDEX same ON one.t (a);
CREATE INDEX same ON "Two".t (a);
CREATE INDEX "Same Too" ON "Two"."T t" ("A a", lower("select")) INCLUDE ("select") WHERE "A a" > 0;
CREATE INDEX IF NOT EXISTS written ON ONLY one.t (a);
