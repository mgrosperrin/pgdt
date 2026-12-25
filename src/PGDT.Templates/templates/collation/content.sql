-- Two texts that only have other capital letters or accents are equal for this collation.
CREATE COLLATION {{schema:identifier}}.{{name:identifier}} (PROVIDER = icu, LOCALE = 'und-u-ks-level1', DETERMINISTIC = false);
