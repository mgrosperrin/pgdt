CREATE SCHEMA common;

CREATE DOMAIN common.email AS text CHECK (VALUE LIKE '%_@_%');

CREATE TABLE common.countries (
    code char(2) NOT NULL,
    name text NOT NULL,
    CONSTRAINT countries_pkey PRIMARY KEY (code)
);
