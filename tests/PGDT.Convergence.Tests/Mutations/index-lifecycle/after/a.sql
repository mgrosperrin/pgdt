CREATE SCHEMA app;
CREATE TABLE app.t (a int, b int);
CREATE TABLE app.new (a int);
CREATE INDEX new_a ON app.new (a);
CREATE INDEX moves ON app.new (a);
CREATE TABLE app.u (a int, CONSTRAINT becomes_constraint UNIQUE (a));
CREATE TABLE app.w (a int);
CREATE UNIQUE INDEX becomes_index ON app.w (a);
