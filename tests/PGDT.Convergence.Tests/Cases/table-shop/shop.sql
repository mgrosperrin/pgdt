CREATE SCHEMA shop;
CREATE TABLE shop.customer (id bigint GENERATED ALWAYS AS IDENTITY, email text NOT NULL, full_name varchar(200) NOT NULL, created_at timestamptz NOT NULL DEFAULT now(), is_active boolean NOT NULL DEFAULT true, settings jsonb NOT NULL DEFAULT '{}');
CREATE TABLE shop.product (id serial, sku varchar(40) NOT NULL, title text NOT NULL DEFAULT '', price numeric(12,2) NOT NULL DEFAULT 0, tags text[] NOT NULL DEFAULT '{}', weight real, search tsvector GENERATED ALWAYS AS (to_tsvector('english'::regconfig, title)) STORED);
CREATE SEQUENCE shop.order_number START 100000 INCREMENT 10;
CREATE TABLE shop.orders (id uuid NOT NULL DEFAULT gen_random_uuid(), number bigint NOT NULL DEFAULT nextval('shop.order_number'), customer_id bigint NOT NULL, status varchar(20) NOT NULL DEFAULT 'new', ordered_on date NOT NULL DEFAULT CURRENT_DATE, note text);
CREATE TABLE shop.order_line (order_id uuid NOT NULL, line smallint NOT NULL, quantity integer NOT NULL DEFAULT 1, unit_price numeric(12,2) NOT NULL, total numeric(14,2) GENERATED ALWAYS AS (quantity * unit_price) STORED);
COMMENT ON TABLE shop.orders IS 'What customers bought.';
COMMENT ON COLUMN shop.orders.number IS 'Shown to the customer.';
