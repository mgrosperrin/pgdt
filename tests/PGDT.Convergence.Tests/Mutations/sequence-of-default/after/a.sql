CREATE SCHEMA app;
-- The name that PostgreSQL would choose is the one of a table.
CREATE TABLE app.used (id serial);
CREATE TABLE app.used_id_seq (x int);
-- PostgreSQL itself needs two statements for this, because each one needs the other.
CREATE SEQUENCE app.order_number OWNED BY app.orders.number;
CREATE TABLE app.orders (number int DEFAULT nextval('app.order_number'));
