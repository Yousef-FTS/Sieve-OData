# Generated PostgreSQL SQL

Captured from the 10,000-product benchmark run. Comments show the approach and the parameter values recorded by EF Core.

## Q1 Exact barcode match

```sql
-- OData (@TypedProperty='000000000042')
SELECT p."Id", p."AvailableStock", p.barcode, p.category_id, p.is_deleted, p.low_stock_threshold, p."Name", p.status
FROM "Products" AS p
WHERE p.status = 'Active' AND NOT (p.is_deleted) AND p.barcode = @TypedProperty;

-- Sieve (@constant='000000000042')
SELECT p."Id", p."AvailableStock", p.barcode, p.category_id, p.is_deleted, p.low_stock_threshold, p."Name", p.status
FROM "Products" AS p
WHERE p.status = 'Active' AND NOT (p.is_deleted) AND p.barcode IS NOT NULL AND p.barcode = @constant;

-- Typed EF Core
SELECT p."Id", p."AvailableStock", p.barcode, p.category_id, p.is_deleted, p.low_stock_threshold, p."Name", p.status
FROM "Products" AS p
WHERE p.status = 'Active' AND NOT (p.is_deleted) AND p.barcode = '000000000042';
```

## Q2 Case-insensitive name search

### Baseline

```sql
-- OData (@TypedProperty_contains='%aspirin%')
SELECT p."Id", p."AvailableStock", p.barcode, p.category_id, p.is_deleted, p.low_stock_threshold, p."Name", p.status
FROM "Products" AS p
WHERE p.status = 'Active' AND NOT (p.is_deleted) AND lower(p."Name") LIKE @TypedProperty_contains;

-- Sieve (@ToUpper_contains='%ASPIRIN%')
SELECT p."Id", p."AvailableStock", p.barcode, p.category_id, p.is_deleted, p.low_stock_threshold, p."Name", p.status
FROM "Products" AS p
WHERE p.status = 'Active' AND NOT (p.is_deleted) AND upper(p."Name") LIKE @ToUpper_contains;

-- Typed EF Core
SELECT p."Id", p."AvailableStock", p.barcode, p.category_id, p.is_deleted, p.low_stock_threshold, p."Name", p.status
FROM "Products" AS p
WHERE p.status = 'Active' AND NOT (p.is_deleted) AND p."Name" ILIKE '%aspirin%';
```

### With case-insensitive collation

On PostgreSQL 18, the benchmark sets the ICU collation on `Products.Name`. Each `LIKE` predicate inherits the column collation.

```sql
CREATE COLLATION product_name_case_insensitive
    (provider = icu, locale = 'und-u-ks-level2', deterministic = false);
ALTER TABLE "Products" ALTER COLUMN "Name" TYPE text COLLATE product_name_case_insensitive;
```

```sql
-- OData (@TypedProperty_contains='%aspirin%')
SELECT p."Id", p."AvailableStock", p.barcode, p.category_id, p.is_deleted, p.low_stock_threshold, p."Name", p.status
FROM "Products" AS p
WHERE p.status = 'Active' AND NOT (p.is_deleted) AND p."Name" LIKE @TypedProperty_contains;

-- Sieve (@constant_contains='%aspirin%')
SELECT p."Id", p."AvailableStock", p.barcode, p.category_id, p.is_deleted, p.low_stock_threshold, p."Name", p.status
FROM "Products" AS p
WHERE p.status = 'Active' AND NOT (p.is_deleted) AND p."Name" LIKE @constant_contains;

-- Typed EF Core
SELECT p."Id", p."AvailableStock", p.barcode, p.category_id, p.is_deleted, p.low_stock_threshold, p."Name", p.status
FROM "Products" AS p
WHERE p.status = 'Active' AND NOT (p.is_deleted) AND p."Name" LIKE '%aspirin%';
```

## Q3 Category and computed stock status

```sql
-- OData (@TypedProperty='42')
SELECT p."Id", p.category_id AS "CategoryId", CASE
    WHEN p."AvailableStock" <= 0 THEN 2
    WHEN p."AvailableStock" <= p.low_stock_threshold THEN 1
    ELSE 0
END AS "StockStatus"
FROM "Products" AS p
WHERE p.status = 'Active' AND NOT (p.is_deleted) AND p.category_id = @TypedProperty AND CASE
    WHEN p."AvailableStock" <= 0 THEN 2
    WHEN p."AvailableStock" <= p.low_stock_threshold THEN 1
    ELSE 0
END = 1;

-- Sieve (@constant='42', @constant1='1')
SELECT p."Id", p.category_id AS "CategoryId", CASE
    WHEN p."AvailableStock" <= 0 THEN 2
    WHEN p."AvailableStock" <= p.low_stock_threshold THEN 1
    ELSE 0
END AS "StockStatus"
FROM "Products" AS p
WHERE p.status = 'Active' AND NOT (p.is_deleted) AND p.category_id = @constant AND CASE
    WHEN p."AvailableStock" <= 0 THEN 2
    WHEN p."AvailableStock" <= p.low_stock_threshold THEN 1
    ELSE 0
END = @constant1;

-- Typed EF Core
SELECT p."Id", p.category_id AS "CategoryId", CASE
    WHEN p."AvailableStock" <= 0 THEN 2
    WHEN p."AvailableStock" <= p.low_stock_threshold THEN 1
    ELSE 0
END AS "StockStatus"
FROM "Products" AS p
WHERE p.status = 'Active' AND NOT (p.is_deleted) AND p.category_id = 42 AND CASE
    WHEN p."AvailableStock" <= 0 THEN 2
    WHEN p."AvailableStock" <= p.low_stock_threshold THEN 1
    ELSE 0
END = 1;
```

## Q4 Category sort, pagination, and total count

```sql
-- OData count
SELECT count(*)
FROM "Products" AS p
INNER JOIN "Categories" AS c ON p.category_id = c."Id"
WHERE p.status = 'Active' AND NOT (p.is_deleted);

-- OData page (@TypedProperty1='25', @TypedProperty='25')
SELECT p."Id", p."Name", c."Name" AS "CategoryName"
FROM "Products" AS p
INNER JOIN "Categories" AS c ON p.category_id = c."Id"
WHERE p.status = 'Active' AND NOT (p.is_deleted)
ORDER BY c."Name", p."Name", p."Id"
LIMIT @TypedProperty1 OFFSET @TypedProperty;

-- Sieve and typed EF Core count
SELECT count(*)::int
FROM "Products" AS p
INNER JOIN "Categories" AS c ON p.category_id = c."Id"
WHERE p.status = 'Active' AND NOT (p.is_deleted);

-- Sieve and typed EF Core page (@p='25')
SELECT p."Id", p."Name", c."Name" AS "CategoryName"
FROM "Products" AS p
INNER JOIN "Categories" AS c ON p.category_id = c."Id"
WHERE p.status = 'Active' AND NOT (p.is_deleted)
ORDER BY c."Name", p."Name", p."Id"
LIMIT @p OFFSET @p;
```
