-- ANALYZE computes them.
CREATE STATISTICS {{schema:identifier}}.{{name:identifier}}
ON {{column:identifier}}, {{otherColumn:identifier}} FROM {{schema:identifier}}.{{table:identifier}};
