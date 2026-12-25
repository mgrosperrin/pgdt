CREATE SCHEMA app;
CREATE TYPE app.state AS ENUM ('on', 'off');
CREATE TYPE public.state AS ENUM ('x');
CREATE TYPE app.pair AS (a app.state, b public.state);
CREATE TYPE app.amounts AS RANGE (SUBTYPE = numeric, MULTIRANGE_TYPE_NAME = public.many_amounts);
CREATE DOMAIN app.name AS text CHECK (VALUE <> '');
CREATE TABLE app.t (a app.state DEFAULT 'on', b state DEFAULT 'x', c app.pair, d app.name, e app.amounts, f many_amounts, CHECK (a = 'on' AND b = 'x'));
