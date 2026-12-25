CREATE SCHEMA app; CREATE SCHEMA other;
CREATE DOMAIN app.mail AS varchar(50) CHECK (VALUE LIKE '%@%');
CREATE TYPE app.money AS (amount numeric(8, 2), currency char(3));
CREATE TABLE app.t (id smallint, mail app.mail, price app.money, code char(4), v varchar(20), ts timestamp(3), n numeric(5), list app.mail[], spans int4range);
