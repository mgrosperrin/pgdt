CREATE VIEW app.a_total AS SELECT status, count(*) AS people FROM app.b_active GROUP BY status;
CREATE VIEW app.b_active AS SELECT * FROM app.c_all WHERE status = 'active';
CREATE VIEW app.c_all AS SELECT * FROM app.people;
CREATE MATERIALIZED VIEW app.a_stored AS SELECT * FROM app.b_active;
