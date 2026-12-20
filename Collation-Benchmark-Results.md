**Q2 — Case-insensitive name search with collation.** On PostgreSQL 18.7, all 30 measured plans used a sequential scan. Each scan recorded 104 shared buffer hits at 10,000 products and 1,031 at 100,000, with zero shared reads. The fixture retains Q1’s indexes and omits EcoMed’s normalized-name expression index.

All three approaches used `LIKE` with the case-insensitive ICU collation on `Name`. Times are from five `EXPLAIN (ANALYZE, BUFFERS)` runs after one warm-up per query.

| **Approach** | **10,000 products, median (range)** | **100,000 products, median (range)** |
| --- | --- | --- |
| Sieve | 11.689 ms (11.580–11.914) | 137.642 ms (129.663–139.428) |
| OData | 11.780 ms (11.459–11.873) | 140.228 ms (138.622–147.879) |
| Typed EF Core | 11.598 ms (11.583–11.881) | 139.046 ms (134.961–142.747) |
