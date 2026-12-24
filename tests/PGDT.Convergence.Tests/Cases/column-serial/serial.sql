CREATE SCHEMA app;
CREATE TABLE app.items (id serial, big bigserial, small smallserial, four serial4, eight serial8 NOT NULL, two serial2);
CREATE TABLE plain (id serial, "Other Id" bigserial);
-- The name is taken, so the sequence gets a number.
CREATE TABLE app.t (a_b serial);
CREATE TABLE app.t_a (b serial);
CREATE TABLE app.a_table_with_a_name_that_is_long_enough_to_be_cut_somewhere (a_column_with_a_long_name_too serial, x serial);
COMMENT ON SEQUENCE app.items_id_seq IS 'Implied';
COMMENT ON COLUMN app.items.id IS 'Key';
