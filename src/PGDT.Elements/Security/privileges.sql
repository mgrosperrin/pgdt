-- What is not as in a new object: acldefault says what PostgreSQL gives to the owner and to every role.
-- A role can also give what it has WITH GRANT OPTION, and only it can take it back: the last column says who gave what.
-- A list that is null is the default one. A new database lets every role use the schema public.
WITH o AS (
    SELECT 'pg_catalog.pg_namespace'::pg_catalog.regclass::pg_catalog.oid AS classid, n.oid, 0 AS subid, n.nspowner AS owner, n.nspacl AS acl, 'n'::pg_catalog."char" AS type, n.nspname = 'public' AS is_public
    FROM pg_catalog.pg_namespace n
    WHERE n.oid = ANY ($1)
    UNION ALL
    SELECT 'pg_catalog.pg_class'::pg_catalog.regclass, c.oid, 0, c.relowner, c.relacl, CASE c.relkind WHEN 'S' THEN 's' ELSE 'r' END::pg_catalog."char", false
    FROM pg_catalog.pg_class c
    WHERE c.relnamespace = ANY ($1) AND c.relkind IN ('r', 'p', 'v', 'm', 'S')
    UNION ALL
    SELECT 'pg_catalog.pg_class'::pg_catalog.regclass, c.oid, a.attnum, c.relowner, a.attacl, 'c', false
    FROM pg_catalog.pg_class c
    JOIN pg_catalog.pg_attribute a ON a.attrelid = c.oid AND NOT a.attisdropped AND a.attnum > 0
    WHERE c.relnamespace = ANY ($1) AND c.relkind IN ('r', 'p', 'v', 'm') AND a.attacl IS NOT NULL
    UNION ALL
    SELECT 'pg_catalog.pg_proc'::pg_catalog.regclass, p.oid, 0, p.proowner, p.proacl, 'f', false
    FROM pg_catalog.pg_proc p
    WHERE p.pronamespace = ANY ($1)
    UNION ALL
    SELECT 'pg_catalog.pg_type'::pg_catalog.regclass, t.oid, 0, t.typowner, t.typacl, 'T', false
    FROM pg_catalog.pg_type t
    WHERE t.typnamespace = ANY ($1))
SELECT o.classid, o.oid, o.subid, pg_catalog.array_agg(CASE d.grantee WHEN 0 THEN 'public' ELSE r.rolname END::pg_catalog.text ORDER BY d.grantee, d.privilege),
       pg_catalog.array_agg(d.privilege ORDER BY d.grantee, d.privilege), pg_catalog.array_agg(d.state ORDER BY d.grantee, d.privilege),
       pg_catalog.array_agg(d.grantors ORDER BY d.grantee, d.privilege)
FROM o
CROSS JOIN LATERAL (
    SELECT COALESCE(a.grantee, s.grantee) AS grantee, COALESCE(a.privilege_type, s.privilege_type) AS privilege,
           CASE WHEN a.grantee IS NULL THEN 'revoked' WHEN a.is_grantable THEN 'grantable' ELSE 'granted' END AS state,
           CASE WHEN a.has_others THEN a.grantors::pg_catalog.text ELSE '[]' END AS grantors
    FROM (
        SELECT e.grantee, e.privilege_type, pg_catalog.bool_or(e.is_grantable) AS is_grantable, pg_catalog.bool_or(e.grantor <> o.owner AND e.grantee <> o.owner) AS has_others,
               pg_catalog.jsonb_agg(g.rolname ORDER BY g.rolname) AS grantors
        FROM pg_catalog.aclexplode(o.acl) e
        JOIN pg_catalog.pg_roles g ON g.oid = e.grantor
        GROUP BY e.grantee, e.privilege_type) a
    FULL JOIN pg_catalog.aclexplode(pg_catalog.acldefault(o.type, o.owner)
        || CASE WHEN o.is_public THEN ARRAY[pg_catalog.makeaclitem(0, o.owner, 'USAGE', false)] END) s ON s.grantee = a.grantee AND s.privilege_type = a.privilege_type
    WHERE s.grantee IS NULL OR a.grantee IS NULL OR a.has_others OR a.is_grantable AND a.grantee <> o.owner) d
LEFT JOIN pg_catalog.pg_roles r ON r.oid = d.grantee
WHERE o.acl IS NOT NULL
GROUP BY o.classid, o.oid, o.subid
