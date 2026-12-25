CREATE SCHEMA shop;
CREATE TABLE shop.products (id integer GENERATED ALWAYS AS IDENTITY PRIMARY KEY, name text NOT NULL, price numeric(10, 2) NOT NULL, tags text[] NOT NULL DEFAULT '{}');
CREATE TABLE shop.orders (id bigint PRIMARY KEY, customer text NOT NULL, placed timestamptz NOT NULL DEFAULT now(), paid boolean NOT NULL DEFAULT false);
CREATE TABLE shop.lines (order_id bigint REFERENCES shop.orders, product integer REFERENCES shop.products, quantity integer NOT NULL CHECK (quantity > 0), PRIMARY KEY (order_id, product));
