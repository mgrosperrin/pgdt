CREATE VIEW shop.order_totals AS
    SELECT o.id, o.customer, o.placed, sum(l.quantity * p.price) AS total, count(*) AS lines
    FROM shop.orders o
    JOIN shop.lines l ON l.order_id = o.id
    JOIN shop.products p ON p.id = l.product
    GROUP BY o.id, o.customer, o.placed;
CREATE VIEW shop.best_customers AS
    SELECT customer, sum(total) AS spent, rank() OVER (ORDER BY sum(total) DESC) AS place
    FROM shop.order_totals GROUP BY customer HAVING sum(total) > 100;
CREATE MATERIALIZED VIEW shop.sales_by_month AS
    SELECT date_trunc('month', placed AT TIME ZONE 'UTC') AS month, sum(total) AS total FROM shop.order_totals GROUP BY 1;
CREATE UNIQUE INDEX sales_by_month_key ON shop.sales_by_month (month);
CREATE VIEW shop.tag_usage AS SELECT t.tag, count(*) AS products FROM shop.products p, unnest(p.tags) AS t (tag) GROUP BY t.tag ORDER BY 2 DESC, 1;
