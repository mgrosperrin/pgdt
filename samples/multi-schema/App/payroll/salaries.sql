CREATE SCHEMA payroll;

CREATE TABLE payroll.salaries (
    employee_id bigint NOT NULL,
    since date NOT NULL,
    amount numeric(12, 2) NOT NULL,
    CONSTRAINT salaries_pkey PRIMARY KEY (employee_id, since),
    CONSTRAINT salaries_employee_id_fkey FOREIGN KEY (employee_id) REFERENCES hr.employees (id)
);

CREATE FUNCTION payroll.current_salary(employee bigint) RETURNS numeric
LANGUAGE sql STABLE
AS $$
    SELECT s.amount FROM payroll.salaries s WHERE s.employee_id = employee ORDER BY s.since DESC LIMIT 1
$$;
