-- pg_get_userbyid does not see the snapshot.
-- A sequence that belongs to a column always has the owner of the table, and the type of the rows of a table too.
SELECT o.classid, o.oid, r.rolname
FROM (
    SELECT 'pg_catalog.pg_namespace'::pg_catalog.regclass::pg_catalog.oid AS classid, n.oid, n.nspowner AS owner
    FROM pg_catalog.pg_namespace n
    WHERE n.oid = ANY ($1)
    UNION ALL
    SELECT 'pg_catalog.pg_class'::pg_catalog.regclass, c.oid, c.relowner
    FROM pg_catalog.pg_class c
    WHERE c.relnamespace = ANY ($1) AND c.relkind IN ('r', 'p', 'v', 'm', 'S') AND NOT (c.relkind = 'S' AND EXISTS (
        SELECT FROM pg_catalog.pg_depend d
        WHERE d.classid = 'pg_catalog.pg_class'::pg_catalog.regclass AND d.objid = c.oid AND d.objsubid = 0
            AND d.refclassid = 'pg_catalog.pg_class'::pg_catalog.regclass AND d.refobjsubid > 0 AND d.deptype IN ('a', 'i')))
    UNION ALL
    SELECT 'pg_catalog.pg_proc'::pg_catalog.regclass, p.oid, p.proowner
    FROM pg_catalog.pg_proc p
    WHERE p.pronamespace = ANY ($1)
    UNION ALL
    SELECT 'pg_catalog.pg_type'::pg_catalog.regclass, t.oid, t.typowner
    FROM pg_catalog.pg_type t
    WHERE t.typnamespace = ANY ($1) AND t.typtype IN ('c', 'd', 'e', 'r')
    UNION ALL
    SELECT 'pg_catalog.pg_collation'::pg_catalog.regclass, c.oid, c.collowner
    FROM pg_catalog.pg_collation c
    WHERE c.collnamespace = ANY ($1)
    UNION ALL
    SELECT 'pg_catalog.pg_event_trigger'::pg_catalog.regclass, e.oid, e.evtowner
    FROM pg_catalog.pg_event_trigger e
    UNION ALL
    SELECT 'pg_catalog.pg_statistic_ext'::pg_catalog.regclass, s.oid, s.stxowner
    FROM pg_catalog.pg_statistic_ext s
    WHERE s.stxnamespace = ANY ($1)) o
JOIN pg_catalog.pg_roles r ON r.oid = o.owner
