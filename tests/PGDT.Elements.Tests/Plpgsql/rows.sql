INSERT INTO app.customer (id, name, email, address) VALUES (1, 'Ada', 'ada@example.com', ROW('1 High Street', 'London')), (2, 'Bob', NULL, NULL);
INSERT INTO app.orders (id, customer_id, status, total, tags) VALUES (1, 1, 'sent', 10, ARRAY['a', 'b']), (2, 1, 'draft', 20, NULL), (3, 2, 'paid', 30, '{}');
INSERT INTO app.order_line VALUES (1, 1, 'tea', 2, 5), (2, 1, 'cup', 1, 20);
INSERT INTO app.node VALUES (1, NULL, 'root'), (2, 1, 'child'), (3, 2, 'leaf');
INSERT INTO app.counter VALUES ('invoice', 41);
