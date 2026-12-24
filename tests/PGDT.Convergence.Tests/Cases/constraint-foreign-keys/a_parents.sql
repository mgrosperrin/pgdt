CREATE SCHEMA ref;
CREATE TABLE ref.country (code char(2) PRIMARY KEY, name text NOT NULL UNIQUE);
CREATE TABLE ref.city (country char(2) REFERENCES ref.country ON UPDATE CASCADE, name text, CONSTRAINT city_pk PRIMARY KEY (country, name));
