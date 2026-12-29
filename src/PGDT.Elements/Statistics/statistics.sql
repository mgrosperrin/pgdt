-- Before version 17, -1 says that nobody chose the amount of detail.
SELECT 'pg_catalog.pg_statistic_ext'::pg_catalog.regclass::pg_catalog.oid, s.oid, n.nspname, s.stxname,
       t.nspname, c.relname, c.relkind = 'm',
       pg_catalog.pg_get_statisticsobjdef(s.oid), NULLIF(s.stxstattarget::pg_catalog.int4, -1), pg_catalog.obj_description(s.oid, 'pg_statistic_ext')
FROM pg_catalog.pg_statistic_ext s
JOIN pg_catalog.pg_namespace n ON n.oid = s.stxnamespace
JOIN pg_catalog.pg_class c ON c.oid = s.stxrelid
JOIN pg_catalog.pg_namespace t ON t.oid = c.relnamespace
WHERE s.stxnamespace = ANY ($1)
