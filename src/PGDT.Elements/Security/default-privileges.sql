-- Without a schema, the list replaces what PostgreSQL gives. With one, it comes in addition.
SELECT 'pg_catalog.pg_default_acl'::pg_catalog.regclass::pg_catalog.oid, o.oid, n.nspname, w.rolname, o.defaclobjtype::pg_catalog.text,
       pg_catalog.array_agg(CASE d.grantee WHEN 0 THEN 'public' ELSE r.rolname END::pg_catalog.text ORDER BY d.grantee, d.privilege),
       pg_catalog.array_agg(d.privilege ORDER BY d.grantee, d.privilege), pg_catalog.array_agg(d.state ORDER BY d.grantee, d.privilege)
FROM pg_catalog.pg_default_acl o
JOIN pg_catalog.pg_roles w ON w.oid = o.defaclrole
LEFT JOIN pg_catalog.pg_namespace n ON n.oid = o.defaclnamespace
CROSS JOIN LATERAL (
    SELECT COALESCE(a.grantee, s.grantee) AS grantee, COALESCE(a.privilege_type, s.privilege_type) AS privilege,
           CASE WHEN a.grantee IS NULL THEN 'revoked' WHEN a.is_grantable THEN 'grantable' ELSE 'granted' END AS state
    FROM pg_catalog.aclexplode(o.defaclacl) a
    FULL JOIN pg_catalog.aclexplode(CASE WHEN o.defaclnamespace = 0 THEN pg_catalog.acldefault(CASE o.defaclobjtype WHEN 'S' THEN 's' ELSE o.defaclobjtype END, o.defaclrole) END) s
        ON s.grantee = a.grantee AND s.privilege_type = a.privilege_type
    WHERE s.grantee IS NULL OR a.grantee IS NULL OR a.is_grantable AND a.grantee <> o.defaclrole) d
LEFT JOIN pg_catalog.pg_roles r ON r.oid = d.grantee
WHERE o.defaclnamespace = 0 OR o.defaclnamespace = ANY ($1)
GROUP BY o.oid, n.nspname, w.rolname, o.defaclobjtype
