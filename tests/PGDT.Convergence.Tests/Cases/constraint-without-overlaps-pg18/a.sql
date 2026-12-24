CREATE EXTENSION btree_gist;
CREATE TABLE price (
    product int, valid daterange, amount numeric, other int4range,
    CONSTRAINT price_key PRIMARY KEY (product, valid WITHOUT OVERLAPS) INCLUDE (amount) WITH (fillfactor = 80),
    CONSTRAINT price_other UNIQUE (amount, other WITHOUT OVERLAPS));
CREATE TABLE sale (
    product int, during daterange,
    CONSTRAINT sale_price FOREIGN KEY (product, PERIOD during) REFERENCES price (product, PERIOD valid),
    CONSTRAINT sale_again FOREIGN KEY (product, PERIOD during) REFERENCES price ON DELETE NO ACTION DEFERRABLE);
