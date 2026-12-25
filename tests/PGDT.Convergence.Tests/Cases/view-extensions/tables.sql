CREATE SCHEMA app; CREATE EXTENSION citext; CREATE EXTENSION pg_trgm;
CREATE TABLE app.t (id integer, name citext, title text);
