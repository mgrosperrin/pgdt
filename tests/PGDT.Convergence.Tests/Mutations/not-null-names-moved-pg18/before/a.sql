CREATE TABLE swapped (a int CONSTRAINT x NOT NULL, b int CONSTRAINT y NOT NULL, c int CONSTRAINT z NOT NULL);
CREATE TABLE moved (a int, b int CONSTRAINT nn NOT NULL);
CREATE TABLE numbered (a int NOT NULL, CONSTRAINT numbered_a_not_null CHECK (a > 0));
CREATE TABLE taken (a int NOT NULL, b int CONSTRAINT nn NOT NULL, c int);
CREATE TABLE given (a int, CONSTRAINT nn CHECK (a > 0));
CREATE TABLE tttttttttttttttttttttttttttttttttttttttttttttttttttttttttttt (xxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxa int CONSTRAINT x NOT NULL, xxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxb int CONSTRAINT y NOT NULL);
