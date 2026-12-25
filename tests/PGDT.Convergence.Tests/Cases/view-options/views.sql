CREATE VIEW app.a WITH (security_barrier) AS SELECT id FROM app.people;
CREATE VIEW app.b WITH (security_invoker = on, security_barrier = false) AS SELECT id FROM app.people;
CREATE VIEW app.c WITH (check_option = 'local') AS SELECT id FROM app.people WHERE id > 1;
CREATE VIEW app.d AS SELECT id FROM app.c WHERE id > 2 WITH CASCADED CHECK OPTION;
CREATE VIEW app.e AS SELECT id FROM app.c WHERE id > 2 WITH CHECK OPTION;
CREATE VIEW app.f WITH (security_invoker = 1) AS SELECT id FROM app.people WITH LOCAL CHECK OPTION;
