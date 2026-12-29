CREATE SCHEMA hr;

CREATE TABLE hr.employees (
    id bigint GENERATED ALWAYS AS IDENTITY,
    email common.email NOT NULL,
    country char(2) NOT NULL,
    CONSTRAINT employees_pkey PRIMARY KEY (id),
    CONSTRAINT employees_country_fkey FOREIGN KEY (country) REFERENCES common.countries (code)
);
