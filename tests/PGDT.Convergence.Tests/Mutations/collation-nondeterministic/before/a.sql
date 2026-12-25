CREATE COLLATION c (PROVIDER = icu, LOCALE = 'und-u-ks-level2'); CREATE TABLE t (a text COLLATE c);
