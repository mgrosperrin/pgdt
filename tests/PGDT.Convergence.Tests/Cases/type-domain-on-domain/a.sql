CREATE DOMAIN base AS int DEFAULT 1 CHECK (VALUE > 0);
CREATE DOMAIN over AS base CHECK (VALUE < 10);
CREATE DOMAIN over_again AS over DEFAULT 5 NOT NULL;
CREATE DOMAIN without_default AS base DEFAULT NULL;
CREATE DOMAIN list AS base[] CHECK (VALUE[1] > 2);
CREATE TABLE t (a over, b over_again, c without_default, d base DEFAULT NULL, e list, f int DEFAULT NULL, CHECK (a > 3), CHECK (b + 1 > 2));
