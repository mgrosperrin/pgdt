-- public has a comment of its own in every database: a project does not have to say it.
SELECT 'pg_catalog.pg_namespace'::pg_catalog.regclass::pg_catalog.oid, n.oid, n.nspname, d.comment,
       d.comment IS DISTINCT FROM CASE n.nspname WHEN 'public' THEN 'standard public schema' END
FROM pg_catalog.pg_namespace n
CROSS JOIN LATERAL (SELECT pg_catalog.obj_description(n.oid, 'pg_namespace')) AS d (comment)
WHERE n.oid = ANY ($1)
