CREATE DOMAIN a_default AS int DEFAULT 1;
CREATE DOMAIN a_default_gone AS int DEFAULT 1;
CREATE DOMAIN not_null AS int;
CREATE DOMAIN null_again AS int NOT NULL;
CREATE DOMAIN checks AS int CONSTRAINT gone CHECK (VALUE > 0) CONSTRAINT changed CHECK (VALUE < 5) CHECK (VALUE <> 3);
CREATE DOMAIN commented AS text CONSTRAINT c CHECK (VALUE <> '');
CREATE TABLE t (a a_default, b a_default_gone, c not_null, d null_again, e checks, f commented);
