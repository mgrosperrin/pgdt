-- An extension belongs to the database and not to a schema, so all are read. PostgreSQL gives each one the comment of its
-- control file: a project does not have to say it, but it can.
SELECT 'pg_catalog.pg_extension'::pg_catalog.regclass::pg_catalog.oid, e.oid, e.extname, n.nspname, e.extversion,
       d.comment, d.comment IS DISTINCT FROM a.comment
FROM pg_catalog.pg_extension e
JOIN pg_catalog.pg_namespace n ON n.oid = e.extnamespace
CROSS JOIN LATERAL (SELECT pg_catalog.obj_description(e.oid, 'pg_extension')) AS d (comment)
LEFT JOIN pg_catalog.pg_available_extensions() a ON a.name = e.extname
