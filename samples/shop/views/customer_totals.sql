CREATE VIEW sales.customer_totals AS
SELECT c.id, c.name, sum(o.total) AS total
FROM sales.customers c
JOIN sales.orders o ON o.customer_id = c.id
GROUP BY c.id, c.name;
