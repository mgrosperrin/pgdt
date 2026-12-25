CREATE VIEW app.a AS SELECT p.id, p.name, p.salary, count(a.id) AS absences FROM app.people p LEFT JOIN app.absences a ON a.person = p.id GROUP BY p.id;
