CREATE SCHEMA app;
CREATE TABLE app.old (a int);
CREATE INDEX old_a ON app.old (a);
CREATE TABLE app.t (a int, b int);
CREATE INDEX moves ON app.t (a);
CREATE TABLE app.u (a int);
CREATE UNIQUE INDEX becomes_constraint ON app.u (a);
CREATE TABLE app.w (a int, CONSTRAINT becomes_index UNIQUE (a));
