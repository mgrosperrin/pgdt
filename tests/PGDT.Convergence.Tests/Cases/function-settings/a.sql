CREATE FUNCTION s1() RETURNS int LANGUAGE sql SET search_path = '' AS 'SELECT 1';
CREATE FUNCTION s2() RETURNS int LANGUAGE sql SET search_path = public, pg_temp SET work_mem = '64MB' AS 'SELECT 1';
CREATE FUNCTION s3() RETURNS int LANGUAGE sql SET search_path TO "$user", public, "My Schema" AS 'SELECT 1';
CREATE FUNCTION s4() RETURNS int LANGUAGE sql SET DateStyle = iso, dmy SET TIME ZONE 'UTC' SET statement_timeout = 100 SET enable_seqscan = off AS 'SELECT 1';
CREATE FUNCTION s5() RETURNS int LANGUAGE sql SET app.name TO 'it''s, "quoted"' SET lock_timeout = '2s' SET random_page_cost = 1.5 AS 'SELECT 1';
CREATE FUNCTION s6() RETURNS int LANGUAGE sql SET search_path = 'public, pg_temp' AS 'SELECT 1';
CREATE FUNCTION s7() RETURNS int LANGUAGE sql SET session_replication_role = replica SET temp_tablespaces = '' AS 'SELECT 1';
