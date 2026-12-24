-- The types of PostgreSQL come before the rows of a table.
CREATE TABLE date (id int);
CREATE SEQUENCE money;
CREATE TABLE names_of_types (a date, b public.date, c money, d date[]);
