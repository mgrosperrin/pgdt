CREATE DOMAIN a_default AS int DEFAULT 2;
CREATE DOMAIN a_default_gone AS int;
CREATE DOMAIN not_null AS int NOT NULL;
CREATE DOMAIN null_again AS int;
CREATE DOMAIN checks AS int CONSTRAINT changed CHECK (VALUE < 6) CHECK (VALUE <> 3) CONSTRAINT new CHECK (VALUE > -9);
CREATE DOMAIN commented AS text CONSTRAINT c CHECK (VALUE <> '');
COMMENT ON DOMAIN commented IS 'x';
COMMENT ON CONSTRAINT c ON DOMAIN commented IS 'y';
CREATE TABLE t (a a_default, b a_default_gone, c not_null, d null_again, e checks, f commented);
