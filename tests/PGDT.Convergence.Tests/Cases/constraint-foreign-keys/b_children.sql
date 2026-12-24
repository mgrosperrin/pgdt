CREATE TABLE node (id int PRIMARY KEY, parent int REFERENCES node ON DELETE CASCADE, next int CONSTRAINT follow REFERENCES node (id) DEFERRABLE INITIALLY DEFERRED);
CREATE TABLE address (
    id int PRIMARY KEY, country char(2) NOT NULL REFERENCES ref.country (code) ON DELETE RESTRICT, city text DEFAULT 'Paris', country_name text REFERENCES ref.country (name) ON DELETE SET NULL ON UPDATE SET DEFAULT,
    FOREIGN KEY (country, city) REFERENCES ref.city MATCH FULL DEFERRABLE,
    CONSTRAINT reversed FOREIGN KEY (city, country) REFERENCES ref.city (name, country) ON DELETE SET DEFAULT (city));
COMMENT ON CONSTRAINT follow ON node IS 'The next one.';
